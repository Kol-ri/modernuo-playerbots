// =====================================================================================
//  PlayerBots / BotPrices.cs
//
//  What NPC shops charge for each item type, so a bot can tell a fair player-vendor price
//  from an absurd one. Read once from every shop list (SBInfo) in the loaded assemblies -
//  the same lists NPC vendors sell from - so it follows the shard's own shops and needs no
//  configuration. Where several shops sell an item, the cheapest price is kept.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;
using Server.Mobiles;

namespace Server.PlayerBots;

public static class BotPrices
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotPrices));

    private static Dictionary<Type, int> _lowest;

    /// <summary>Builds the table now (start-up) instead of on the first shopping trip.</summary>
    public static void Build() => _lowest ??= Load();

    /// <summary>The lowest price any NPC shop charges for one <paramref name="type"/>.</summary>
    public static bool TryGetNpcPrice(Type type, out int price)
    {
        Build();
        return _lowest.TryGetValue(type, out price);
    }

    private static Dictionary<Type, int> Load()
    {
        var table = new Dictionary<Type, int>();
        var shops = 0;
        var failed = 0;

        foreach (var assembly in AssemblyHandler.Assemblies ?? [])
        {
            foreach (var type in AssemblyHandler.GetTypeCache(assembly).Types)
            {
                if (type.IsAbstract || type.ContainsGenericParameters || !type.IsSubclassOf(typeof(SBInfo)) ||
                    type.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                List<GenericBuyInfo> buyInfo;

                try
                {
                    buyInfo = ((SBInfo)Activator.CreateInstance(type))?.BuyInfo;
                }
                catch (Exception)
                {
                    // A shop list that cannot be built without its vendor; its items keep no price.
                    failed++;
                    continue;
                }

                if (buyInfo == null)
                {
                    continue;
                }

                shops++;

                foreach (var info in buyInfo)
                {
                    if (info?.Type == null || info.Price <= 0)
                    {
                        continue;
                    }

                    if (!table.TryGetValue(info.Type, out var known) || info.Price < known)
                    {
                        table[info.Type] = info.Price;
                    }
                }
            }
        }

        logger.Information(
            "PlayerBots: NPC prices for {Items} item types from {Shops} shop lists ({Failed} skipped)",
            table.Count,
            shops,
            failed
        );

        return table;
    }
}
