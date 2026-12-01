// =====================================================================================
//  PlayerBots / BotOrphans.cs
//
//  Orphan bot bodies: bot bodies whose profile is gone. Profiles are written to bots.json
//  the moment a bot is created or deleted, bodies only at the next world save, so a stop
//  without a save after [BotDelete (or a crash) brings the body back without its profile.
//  Start-up drops profiles whose body is missing, but nothing else ever finds bodies whose
//  profile is missing: they stand where they were, brainless.
//
//  A body counts as an orphan only if it is a PlayerMobile with no account and no
//  Mobile.Player flag that is not in bots.json. Every real player's character has an
//  account and the Player flag (only character creation makes PlayerMobiles), so no real
//  character can match. The scan uses a whole-map spatial query on each facet; the Internal
//  map has no spatial index and is skipped (that is where logged-out players are kept, and
//  bot bodies never go there).
//
//  [BotOrphans lists them; [BotOrphans delete deletes them.
// =====================================================================================

using System.Collections.Generic;
using Server.Commands;
using Server.Mobiles;
using Server.Multis;

namespace Server.PlayerBots;

public static class BotOrphans
{
    public static void Configure()
    {
        CommandSystem.Register("BotOrphans", AccessLevel.GameMaster, BotOrphans_OnCommand);
    }

    /// <summary>Every orphan bot body on the facets. Cold path: a full scan of each map.</summary>
    public static List<PlayerMobile> Find()
    {
        var known = BotManager.ProfileSerials();
        var orphans = new List<PlayerMobile>();

        foreach (var map in Map.AllMaps)
        {
            if (map == null || map == Map.Internal)
            {
                continue;
            }

            foreach (var m in map.GetMobilesInBounds<PlayerMobile>(new Rectangle2D(0, 0, map.Width, map.Height)))
            {
                if (IsOrphan(m, known))
                {
                    orphans.Add(m);
                }
            }
        }

        return orphans;
    }

    private static bool IsOrphan(PlayerMobile m, HashSet<uint> known) =>
        !m.Deleted && m.Account == null && !m.Player && !known.Contains(m.Serial.Value);

    /// <summary>One line for a list or the log.</summary>
    public static string Describe(PlayerMobile m) =>
        $"{m.Name} ({m.Serial}) at {m.Location} on {m.Map}{(BaseHouse.HasHouse(m) ? ", owns a house" : "")}";

    [Usage("BotOrphans")]
    [Description("Lists bot bodies with no bot profile (name, serial, location, facet).")]
    private static void BotOrphans_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var orphans = Find();

        from.SendMessage($"{orphans.Count} orphan bot bodies:");

        foreach (var m in orphans)
        {
            from.SendMessage($"  {Describe(m)}");
        }
    }
}
