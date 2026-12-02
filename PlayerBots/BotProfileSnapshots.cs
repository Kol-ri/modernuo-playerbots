// =====================================================================================
//  PlayerBots / BotProfileSnapshots.cs
//
//  Saves the bot profiles with every world save and at shutdown. Profiles change all the
//  time (memory notes, for one) without anything else writing bots.json, so without this
//  those changes would be lost at every restart.
//
//  With each world save, bots.json is rewritten and, if playerBots.profileBackups (default
//  20) is above 0, a copy goes to Backups/PlayerBots/bots-<save time>.json, the newest that
//  many kept, so profiles and bodies can be restored from the same point in time.
//
//  Two halves, split by thread:
//    - EventSink.WorldSave runs on the game loop right after the world is serialized: the
//      profiles are turned into JSON there (game state is only read on the loop) and handed
//      over as an immutable snapshot.
//    - EventSink.WorldSavePostSnapshot runs on ModernUO's world-save writer thread once the
//      save files are written (where AutoArchive makes its backups): bots.json and the
//      snapshot are written there, off the loop. Writes to a network or pooled-disk share can
//      take 100-300 ms, too long to do on the loop. No game state is touched on that thread,
//      and BotProfileStore.Save holds game-thread writes of bots.json back until it is done.
//
//  EventSink.Shutdown writes bots.json once more on the game loop, after Core has waited
//  for any world-save write.
//
//  Read-only mode (see BotProfileStore) writes nothing: an empty or partial list would
//  replace the profiles that could not be read and push the good snapshots out of the set.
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
        if (BotConfig.Enabled)
        {
            EventSink.WorldSave += OnWorldSave;
            EventSink.WorldSavePostSnapshot += OnWorldSavePostSnapshot;
            EventSink.Shutdown += OnShutdown;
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
                "PlayerBots: serializing {Count} profiles for the world save took {Ms} ms on the game loop",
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

        if (pending == null)
        {
            return;
        }

        BotProfileStore.WriteFile(pending.Json);

        if (BotConfig.ProfileBackups > 0)
        {
            BotProfileStore.WriteSnapshot(pending.Json, pending.At, BotConfig.ProfileBackups);
        }
    }

    private static void OnShutdown()
    {
        if (BotProfileStore.ReadOnly || !BotManager.ProfilesLoaded)
        {
            return;
        }

        // A shutdown that starts off the loop (an external process exit) may run while the
        // loop still changes profiles; they are only read on the loop.
        if (Thread.CurrentThread != Core.Thread)
        {
            logger.Warning("PlayerBots: shutdown off the game loop; bots.json not written (it holds the last world save)");
            return;
        }

        BotManager.SaveProfilesAtShutdown();
    }
}
