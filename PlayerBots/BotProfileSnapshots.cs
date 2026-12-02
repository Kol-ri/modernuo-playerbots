// =====================================================================================
//  PlayerBots / BotProfileSnapshots.cs
//
//  A copy of the bot profiles taken with every world save, so profiles and bodies can be
//  restored from the same point in time: Backups/PlayerBots/bots-<save time>.json, the
//  newest playerBots.profileBackups (default 20) kept.
//
//  Two halves, split by thread:
//    - EventSink.WorldSave runs on the game loop right after the world is serialized: the
//      profiles are turned into JSON there (game state is only read on the loop) and handed
//      over as an immutable snapshot.
//    - EventSink.WorldSavePostSnapshot runs on ModernUO's world-save writer thread once the
//      save files are written (where AutoArchive makes its backups): the file is written and
//      old ones pruned there, off the loop. Writes to a network or pooled-disk share can take
//      100-300 ms, too long to do on the loop. No game state is touched on that thread.
//
//  Read-only mode (see BotProfileStore) writes no snapshots: an empty or partial list would
//  push the good snapshots out of the kept set.
// =====================================================================================

using System;
using System.Diagnostics;
using System.Threading;
using Server.Logging;

namespace Server.PlayerBots;

public static class BotProfileSnapshots
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotProfileSnapshots));

    private sealed class Pending
    {
        public string Json;
        public DateTime At;
    }

    // The only hand-off between the two threads: set on the loop, taken by the writer thread.
    private static Pending _pending;

    public static void Configure()
    {
        if (BotConfig.Enabled && BotConfig.ProfileBackups > 0)
        {
            EventSink.WorldSave += OnWorldSave;
            EventSink.WorldSavePostSnapshot += OnWorldSavePostSnapshot;
        }
    }

    // Game loop.
    private static void OnWorldSave()
    {
        if (BotProfileStore.ReadOnly || !BotManager.ProfilesLoaded)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        var json = BotManager.SerializeProfiles();
        watch.Stop();

        if (watch.ElapsedMilliseconds >= 50)
        {
            logger.Warning(
                "PlayerBots: serializing {Count} profiles for the snapshot took {Ms} ms on the game loop",
                BotManager.ProfileCount,
                watch.ElapsedMilliseconds
            );
        }

        Volatile.Write(ref _pending, new Pending { Json = json, At = DateTime.Now });
    }

    // World-save writer thread.
    private static void OnWorldSavePostSnapshot(WorldSavePostSnapshotEventArgs args)
    {
        var pending = Interlocked.Exchange(ref _pending, null);

        if (pending != null)
        {
            BotProfileStore.WriteSnapshot(pending.Json, pending.At, BotConfig.ProfileBackups);
        }
    }
}
