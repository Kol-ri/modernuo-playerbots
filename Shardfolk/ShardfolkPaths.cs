// =====================================================================================
//  Shardfolk / ShardfolkPaths.cs
//
//  Where the module keeps its files: Distribution/Data/Shardfolk (bots.json, waypoints.json,
//  spawnpoints.json) and Distribution/Backups/Shardfolk (profile snapshots).
//
//  Shards set up before the rename have Data/PlayerBots instead. On first use, if
//  Data/Shardfolk does not exist and Data/PlayerBots does, the whole folder is copied across
//  (into a temporary folder first, so a failed copy never leaves a half-filled
//  Data/Shardfolk). Data/PlayerBots is left untouched as a backup and is not read again.
// =====================================================================================

using System;
using System.IO;
using Server.Logging;

namespace Server.Shardfolk;

public static class ShardfolkPaths
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(ShardfolkPaths));

    private static readonly string _dataDir = Path.Combine(AppContext.BaseDirectory, "Data", "Shardfolk");
    private static readonly string _legacyDataDir = Path.Combine(AppContext.BaseDirectory, "Data", "PlayerBots");

    private static bool _migrationChecked;

    /// <summary>Distribution/Data/Shardfolk, copied from Data/PlayerBots on first use if needed.</summary>
    public static string DataDir
    {
        get
        {
            if (!_migrationChecked)
            {
                _migrationChecked = true;
                CopyLegacyData();
            }

            return _dataDir;
        }
    }

    /// <summary>Where the per-world-save profile snapshots go (Distribution/Backups/Shardfolk).</summary>
    public static string BackupDir { get; } = Path.Combine(AppContext.BaseDirectory, "Backups", "Shardfolk");

    private static void CopyLegacyData()
    {
        if (Directory.Exists(_dataDir) || !Directory.Exists(_legacyDataDir))
        {
            return;
        }

        var tmp = _dataDir + ".copying";

        try
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, true);
            }

            var files = CopyTree(_legacyDataDir, tmp);
            Directory.Move(tmp, _dataDir);

            logger.Warning(
                "Shardfolk: copied {Files} files from {Old} to {New}. The old folder is left as a backup and no longer read; delete it once you are happy",
                files,
                _legacyDataDir,
                _dataDir
            );
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not copy {Old} to {New}; copy it by hand while the server is stopped", _legacyDataDir, _dataDir);
        }
    }

    private static int CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        var count = 0;

        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            File.SetLastWriteTimeUtc(Path.Combine(to, Path.GetFileName(file)), File.GetLastWriteTimeUtc(file));
            count++;
        }

        foreach (var dir in Directory.GetDirectories(from))
        {
            count += CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
        }

        return count;
    }
}
