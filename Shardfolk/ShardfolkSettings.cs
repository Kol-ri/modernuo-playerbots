// =====================================================================================
//  Shardfolk / ShardfolkSettings.cs
//
//  Resolves setting keys. Settings live under "shardfolk.*" in modernuo.json. Shards set up
//  before the rename (when the module was called PlayerBots) still have "playerBots.*" keys:
//  those are read when the shardfolk.* key is missing, and start-up logs one warning naming
//  every old key to rename. Keys are only read, never written.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;

namespace Server.Shardfolk;

public static class ShardfolkSettings
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(ShardfolkSettings));

    public const string Prefix = "shardfolk.";
    public const string LegacyPrefix = "playerBots.";

    // Old keys read because no shardfolk.* key replaced them, and old keys ignored because one did.
    private static readonly SortedSet<string> _legacyUsed = new(StringComparer.Ordinal);
    private static readonly SortedSet<string> _legacyIgnored = new(StringComparer.Ordinal);
    private static bool _reported;

    private static bool Has(string key) => ServerConfiguration.GetSetting(key, (string)null) != null;

    /// <summary>
    /// The full key to read for <paramref name="name"/> (e.g. "maxBots" or "parties.leash"):
    /// shardfolk.name, or playerBots.name when only that one is set.
    /// </summary>
    public static string Key(string name)
    {
        var key = Prefix + name;
        var legacy = LegacyPrefix + name;

        if (!Has(legacy))
        {
            return key;
        }

        var useLegacy = !Has(key);
        var added = useLegacy ? _legacyUsed.Add(legacy) : _legacyIgnored.Add(legacy);

        // A config class first read after the start-up report still gets its warning.
        if (added && _reported)
        {
            logger.Warning(
                useLegacy
                    ? "Shardfolk: modernuo.json uses the old setting name {Old}; rename it to {New}"
                    : "Shardfolk: modernuo.json has both {Old} and {New}; the old one is ignored, remove it",
                legacy,
                key
            );
        }

        return useLegacy ? legacy : key;
    }

    /// <summary>Logs, once, every old playerBots.* key read so far. Called at start-up.</summary>
    public static void ReportLegacyKeys()
    {
        if (_reported)
        {
            return;
        }

        _reported = true;

        if (_legacyUsed.Count == 0 && _legacyIgnored.Count == 0)
        {
            return;
        }

        logger.Warning(
            "Shardfolk: modernuo.json still uses the old PlayerBots setting names. Rename playerBots.* to shardfolk.* " +
            "(same values) for: {Used}{Ignored}",
            _legacyUsed.Count > 0 ? string.Join(", ", _legacyUsed) : "(none)",
            _legacyIgnored.Count > 0
                ? $". Ignored because the shardfolk.* key is also set, remove: {string.Join(", ", _legacyIgnored)}"
                : ""
        );
    }
}
