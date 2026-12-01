// =====================================================================================
//  PlayerBots / BotEconomy.cs
//
//  The "do real player things" actions: buy from player vendors, buy from NPC vendors,
//  and place a house. Each one is a plain static method that takes the bot's body, so
//  you can call them from the brain, from a command, or from your own code.
//
//  IMPORTANT: bots are real PlayerMobiles with no network connection (NetState == null).
//  ModernUO's own code mostly copes with that (SendMessage etc. just do nothing), but
//  any code that *opens a gump* for the player will not work for a bot - so instead of
//  driving the gumps we call the same underlying methods the gumps call.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;
using Server.Multis;
using Server.Multis.Deeds;

namespace Server.PlayerBots;

public static class BotEconomy
{
    // ---- 1. PLAYER VENDORS ------------------------------------------------------------
    //
    // The normal flow is: player double-clicks an item -> PlayerVendor.TryToBuy ->
    // PlayerVendorBuyGump -> OnResponse does the actual work. The gump can't be used by a
    // bot, so this method repeats the gump's checks and payment steps.
    //
    // MAINTENANCE NOTE: this duplicates logic from Gumps/PlayerVendorGumps.cs
    // (PlayerVendorBuyGump.OnResponse). If you update ModernUO and that code changes,
    // compare the two.
    //
    // Returns true if something was bought.
    public static bool TryBuyFromPlayerVendor(PlayerMobile bot, PlayerVendor vendor, BotProfile profile)
    {
        if (vendor?.Backpack == null || bot.Backpack == null || vendor.Deleted)
        {
            return false;
        }

        // Same gate the gump uses: range, line of sight/visibility, bans, alive.
        if (!vendor.CanInteractWith(bot, false) || vendor.IsOwner(bot))
        {
            return false;
        }

        // Snapshot first so we never modify the vendor's pack while enumerating it.
        var candidates = new List<VendorItem>();

        foreach (var item in vendor.Backpack.Items)
        {
            var vi = vendor.GetVendorItem(item);

            if (vi == null || !vi.IsForSale || !vi.Valid)
            {
                continue;
            }

            // The server blocks buying items listed less than a minute ago. Match that.
            if (vi.Created + TimeSpan.FromMinutes(1.0) > Core.Now)
            {
                continue;
            }

            if (vi.Price > profile.MaxPricePerItem || !WantsItem(profile, vi.Item))
            {
                continue;
            }

            candidates.Add(vi);
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        // Pick one at random. Replace with scoring (cheapest, best quality, ...) if you like.
        var chosen = candidates[Utility.Random(candidates.Count)];

        var gold = bot.Backpack.GetAmount(typeof(Gold)) + Banker.GetBalance(bot);

        if (gold < chosen.Price || gold - chosen.Price < profile.GoldReserve / 4)
        {
            return false; // Can't afford it, or it would leave the bot broke.
        }

        if (!bot.PlaceInBackpack(chosen.Item))
        {
            return false; // Pack full.
        }

        // Pay: pack gold first, then bank, exactly like the gump.
        var left = chosen.Price;
        left -= bot.Backpack.ConsumeUpTo(typeof(Gold), left);

        if (left > 0)
        {
            Banker.Withdraw(bot, left);
        }

        vendor.HoldGold += chosen.Price; // The vendor holds the owner's takings.

        profile.Remember($"Bought {chosen.Item.GetType().Name} for {chosen.Price}gp from {vendor.Name}'s shop.");
        return true;
    }

    /// <summary>Does this bot want this item? Edit to taste.</summary>
    private static bool WantsItem(BotProfile profile, Item item)
    {
        if (profile.WantList.Count == 0)
        {
            return false; // No wants = window shopper only.
        }

        var typeName = item.GetType().Name;

        foreach (var want in profile.WantList)
        {
            if (typeName.Contains(want, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // ---- 2. NPC VENDORS ---------------------------------------------------------------
    //
    // WHY NOT JUST CALL vendor.OnSellItems / OnBuyItems?
    // Those methods also open bulk-order gumps and create Bulk Order Deeds for the seller.
    // A bot has no client to answer the gump, so every sale could leave an orphaned BOD item
    // in the world. So these methods do the same price lookups and payments through the
    // vendor's public data (GetSellInfo / GetBuyInfo) and skip the BOD and buyback parts.
    //
    // MAINTENANCE NOTE: this mirrors BaseVendor.OnSellItems / OnBuyItems. If you update
    // ModernUO and vendor behaviour changes, compare them.

    /// <summary>Tile distance (the bigger of the X and Y gaps), the way UO measures range.</summary>
    public static int Distance(Point3D a, Point3D b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public static int PackGold(PlayerMobile bot) => bot.Backpack?.GetAmount(typeof(Gold)) ?? 0;

    /// <summary>Applies BotConfig.GoldPayoutPercent. Use for every gold payout to a bot.</summary>
    public static int Scale(int gold) => (int)(gold * (long)BotConfig.GoldPayoutPercent / 100);

    public static void GiveGold(PlayerMobile bot, int amount)
    {
        while (amount > 60000)
        {
            bot.AddToBackpack(new Gold(60000));
            amount -= 60000;
        }

        if (amount > 0)
        {
            bot.AddToBackpack(new Gold(amount));
        }
    }

    /// <summary>Would this vendor buy at least one pack item that matches <paramref name="filter"/>?</summary>
    private static bool WouldBuyAny(BaseVendor vendor, PlayerMobile bot, Func<Item, bool> filter)
    {
        var sellInfo = vendor.GetSellInfo();

        foreach (var item in bot.Backpack.Items)
        {
            if (!filter(item))
            {
                continue;
            }

            foreach (var ssi in sellInfo)
            {
                if (ssi.IsSellable(item))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Nearest NPC vendor (within range of <paramref name="near"/>) that would buy something the bot carries.</summary>
    /// <summary>Stops bots piling into one shop: when choosing a forge, vendor, banker, mine or
    /// hangout, every bot already within 6 tiles of it counts as this many extra tiles of
    /// distance, so the next bot picks a quieter one. 0 = always the nearest.</summary>
    public const int CrowdPenaltyTiles = 15;

    /// <summary>A mine/spot with this many bots or more is skipped when there are alternatives.</summary>
    public const int CrowdedAt = 5;

    /// <summary>How many bots are within <paramref name="radius"/> tiles of p.</summary>
    public static int CrowdAt(Map map, Point3D p, int radius = 6)
    {
        var n = 0;
        foreach (var m in map.GetMobilesInRange<PlayerMobile>(p, radius))
        {
            if (BotManager.IsBot(m))
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>Distance, plus a penalty for every bot already there (CrowdPenaltyTiles).</summary>
    public static int CrowdedDistance(Map map, Point3D from, Point3D to) =>
        Distance(from, to) + (CrowdPenaltyTiles > 0 ? CrowdAt(map, to) * CrowdPenaltyTiles : 0);

    public static BaseVendor FindVendorBuying(PlayerMobile bot, Point3D near, int range, Func<Item, bool> filter)
    {
        if (bot.Map == null || bot.Map == Map.Internal || bot.Backpack == null)
        {
            return null;
        }

        BaseVendor best = null;
        var bestDist = int.MaxValue;

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(near, range))
        {
            if (v.Deleted || !v.IsActiveBuyer || !v.CheckVendorAccess(bot) || !WouldBuyAny(v, bot, filter))
            {
                continue;
            }

            var d = CrowdedDistance(bot.Map, bot.Location, v.Location);

            if (d < bestDist)
            {
                best = v;
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>Nearest NPC vendor that currently has <paramref name="type"/> in stock.</summary>
    public static BaseVendor FindVendorSelling(PlayerMobile bot, Point3D near, int range, Type type)
    {
        if (bot.Map == null || bot.Map == Map.Internal)
        {
            return null;
        }

        BaseVendor best = null;
        var bestDist = int.MaxValue;

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(near, range))
        {
            if (v.Deleted || !v.IsActiveSeller || !v.CheckVendorAccess(bot))
            {
                continue;
            }

            foreach (var bii in v.GetBuyInfo())
            {
                if (bii is GenericBuyInfo g && g.Type == type && g.Amount > 0)
                {
                    var d = CrowdedDistance(bot.Map, bot.Location, v.Location);

                    if (d < bestDist)
                    {
                        best = v;
                        bestDist = d;
                    }

                    break;
                }
            }
        }

        return best;
    }

    public static Banker FindBanker(Map map, Point3D near, int range)
    {
        if (map == null || map == Map.Internal)
        {
            return null;
        }

        Banker best = null;
        var bestDist = int.MaxValue;

        foreach (var b in map.GetMobilesInRange<Banker>(near, range))
        {
            var d = CrowdedDistance(map, near, b.Location);

            if (!b.Deleted && d < bestDist)
            {
                best = b;
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>
    /// Sells every pack item matching <paramref name="filter"/> that this vendor buys.
    /// Returns the gold earned (already added to the bot's pack).
    /// </summary>
    public static int SellToNpcVendor(PlayerMobile bot, BaseVendor vendor, Func<Item, bool> filter)
    {
        if (vendor == null || vendor.Deleted || bot.Backpack == null || !vendor.IsActiveBuyer ||
            !vendor.CheckVendorAccess(bot))
        {
            return 0;
        }

        var sellInfo = vendor.GetSellInfo();
        var buyInfo = vendor.GetBuyInfo();
        var items = new List<Item>(bot.Backpack.Items); // Snapshot: we change the pack as we go
        var total = 0;

        foreach (var item in items)
        {
            if (item.Deleted || !item.Movable || !filter(item) || item is Container c && c.Items.Count != 0)
            {
                continue;
            }

            foreach (var ssi in sellInfo)
            {
                if (!ssi.IsSellable(item))
                {
                    continue;
                }

                var amount = item.Amount;
                var price = ssi.GetSellPriceFor(item) * amount; // Read BEFORE consuming the item

                // If the vendor resells this kind of item, put it back into the vendor's stock
                // so players (and crafter bots) can buy it. Otherwise it just vanishes.
                var restocked = false;

                if (ssi.IsResellable(item))
                {
                    foreach (var bii in buyInfo)
                    {
                        if (bii.Restock(item, amount))
                        {
                            item.Consume(amount);
                            restocked = true;
                            break;
                        }
                    }
                }

                if (!restocked)
                {
                    item.Delete();
                }

                total += price;
                break;
            }
        }

        total = Scale(total);

        if (total > 0)
        {
            GiveGold(bot, total);
            bot.PlaySound(0x37); // Gold dropping
        }

        return total;
    }

    /// <summary>
    /// Buys up to <paramref name="wanted"/> of <paramref name="type"/> (a stackable item such
    /// as IronIngot) from the vendor's stock, keeping at least <paramref name="keepGold"/>
    /// in the pack. Returns how many were bought (0 if out of stock or too poor).
    /// </summary>
    public static int BuyFromNpcVendor(PlayerMobile bot, BaseVendor vendor, Type type, int wanted, int keepGold)
    {
        if (vendor == null || vendor.Deleted || bot.Backpack == null || !vendor.IsActiveSeller ||
            !vendor.CheckVendorAccess(bot))
        {
            return 0;
        }

        foreach (var bii in vendor.GetBuyInfo())
        {
            if (bii is not GenericBuyInfo g || g.Type != type || g.Amount <= 0 || g.Price <= 0)
            {
                continue;
            }

            var afford = (PackGold(bot) - keepGold) / g.Price;
            var count = Math.Min(Math.Min(wanted, g.Amount), afford);

            if (count <= 0)
            {
                return 0;
            }

            if (g.GetEntity() is not Item item)
            {
                return 0;
            }

            if (!bot.Backpack.ConsumeTotal(typeof(Gold), count * g.Price))
            {
                item.Delete();
                return 0;
            }

            item.Amount = count;
            g.Amount -= count; // Vendor stock goes down; it restocks on its own timer.
            bot.AddToBackpack(item);
            bot.PlaySound(0x37);

            return count;
        }

        return 0;
    }

    /// <summary>Moves gold above <paramref name="keep"/> from the pack into the bank box.</summary>
    public static void DepositExtraGold(PlayerMobile bot, int keep)
    {
        var extra = PackGold(bot) - keep;

        if (extra <= 0 || bot.Backpack == null)
        {
            return;
        }

        if (bot.Backpack.ConsumeTotal(typeof(Gold), extra) && !Banker.Deposit(bot, extra))
        {
            GiveGold(bot, extra); // Bank full: keep the money rather than destroy it
        }
    }

    // ---- DEATH ------------------------------------------------------------------------
    //
    // A dead bot is a ghost for ReviveDelaySeconds, then is carried to the nearest decent
    // healer (or its home spot), resurrected, re-dressed, and charged a gold fee.
    public static void ReviveAtHealer(PlayerMobile bot, BotProfile profile)
    {
        var map = bot.Map == null || bot.Map == Map.Internal ? Map.Felucca : bot.Map;
        var home = new Point3D(profile.HomeX, profile.HomeY, profile.HomeZ);

        BaseHealer best = null;
        var bestDist = int.MaxValue;

        foreach (var h in map.GetMobilesInRange<BaseHealer>(home, 200))
        {
            // Evil healers only resurrect murderers; skip them.
            if (h.Deleted || h is EvilHealer or EvilWanderingHealer)
            {
                continue;
            }

            var d = Distance(home, h.Location);

            if (d < bestDist)
            {
                best = h;
                bestDist = d;
            }
        }

        var target = best != null ? best.Location : home;

        if (!BotPopulator.TryFindSpot(map, target.X, target.Y, target.Z, 3, out var spot))
        {
            spot = target;
        }

        bot.MoveToWorld(spot, map);
        bot.Resurrect();

        bot.Hits = bot.HitsMax;
        bot.Stam = bot.StamMax;
        bot.Mana = bot.ManaMax;

        // Death takes the clothes (they are on the corpse). The pack itself stays with the bot.
        if (bot.Backpack == null)
        {
            bot.AddItem(new Backpack { Movable = false });
        }

        BotManager.DressBot(bot);

        var fee = PackGold(bot) * BotConfig.ReviveGoldLossPercent / 100;

        if (fee > 0)
        {
            bot.Backpack.ConsumeTotal(typeof(Gold), fee);
        }
    }

    // ---- 3. HOUSES --------------------------------------------------------------------
    //
    // A house is created by a HouseDeed. HouseDeed.OnPlacement(from, point) does ALL the
    // checks the normal "click the deed, then target the ground" flow does (terrain,
    // blocking items, region rules, one-house-per-account) and creates the house.
    // So bots use it exactly like players, and your housing rules apply to them too.
    //
    // The bot needs a deed in its backpack. Give it one with [add SmallBrickHouseDeed
    // (target the bot's pack), or have your manager buy/spawn one as part of a "builder" job.
    //
    // 'site' is the spot the player would have clicked on (the house centre is computed
    // from the deed's offset). Pre-scan good plots yourself and keep them in a list; the
    // BotManager.BuildSites list is where to put them.
    public static bool TryPlaceHouse(PlayerMobile bot, Point3D site)
    {
        var deed = bot.Backpack?.FindItemByType<HouseDeed>();

        // Bots have no account, so HasAccountHouse is always false for them; check the
        // character itself so one bot can't place a house every cycle.
        if (deed == null || BaseHouse.HasHouse(bot))
        {
            return false;
        }

        // OnPlacement deletes the deed and creates the house on success. It reports
        // failures via messages to 'bot', which a bot never sees - so check the result
        // by looking at whether the deed is gone.
        deed.OnPlacement(bot, site);

        return deed.Deleted;
    }
}
