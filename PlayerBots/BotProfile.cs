// =====================================================================================
//  PlayerBots / BotProfile.cs
//
//  A BotProfile is the "soul" of a bot: who it is, how it talks, what it wants.
//  The *body* is a normal PlayerMobile in the world (saved by ModernUO as usual).
//  The profile lives in a JSON file next to your shard so you can edit it by hand
//  while the server is stopped, and so ModernUO's save format is not touched at all.
//
//  File:  <Distribution>/Data/PlayerBots/bots.json
//
//  To add your own fields: add a property here, that's it. System.Text.Json will
//  read/write it automatically. Missing fields in old files just take the default.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Server.Logging;

namespace Server.PlayerBots;

public class BotProfile
{
    // ---- Identity -----------------------------------------------------------------

    /// <summary>Raw serial of the PlayerMobile body. 0 = not spawned yet.</summary>
    public uint Serial { get; set; }

    public string Name { get; set; } = "Test Bot";

    /// <summary>
    /// Free text that is pasted into the LLM prompt. This is where the realism comes from.
    /// Example: "A grumpy dwarven blacksmith from Minoc. Short sentences. Hates mages.
    /// Talks like an old UO player, no emojis, no modern slang."
    /// </summary>
    public string Persona { get; set; } = "A friendly adventurer. Uses 90's slang.";

    // ---- Behaviour knobs ---------------------------------------------------------

    /// <summary>What the bot does when it has nothing urgent. Used by BotBrain.PickNextActivity.
    /// Ideas: "crafter", "miner", "adventurer", "merchant", "socialite", "builder".</summary>
    public string Job { get; set; } = "adventurer";

    /// <summary>0-100. Chance (per eligible chance to speak) that the bot talks up.</summary>
    public int Chattiness { get; set; } = 70;

    /// <summary>The bot tries to stay above this much gold before it goes shopping.</summary>
    public int GoldReserve { get; set; } = 500;

    /// <summary>Item type names the bot is happy to buy from player vendors
    /// (matched against the item's type name, e.g. "PlateChest", "Spellbook").</summary>
    public List<string> WantList { get; set; } = new();

    /// <summary>The most a bot will pay for any one item from a player vendor.</summary>
    public int MaxPricePerItem { get; set; } = 5000;

    /// <summary>Where the bot "lives". Set by the manager to the spawn point.</summary>
    public int HomeX { get; set; }
    public int HomeY { get; set; }
    public int HomeZ { get; set; }
    public string HomeMap { get; set; } = "Felucca";

    // ---- Memory (fed to the LLM so conversations feel continuous) ----------------

    /// <summary>Short rolling notes, e.g. "Met Dave near Britain bank, he sold me a mace".
    /// Capped by BotConfig.MaxMemoryNotes. Newest last.</summary>
    public List<string> Memory { get; set; } = new();

    public void Remember(string note)
    {
        Memory.Add(note);
        while (Memory.Count > BotConfig.MaxMemoryNotes)
        {
            Memory.RemoveAt(0);
        }
    }
}

/// <summary>Reads/writes bots.json. Called only from the game thread.</summary>
public static class BotProfileStore
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotProfileStore));

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "Data", "PlayerBots", "bots.json");

    /// <summary>True if the last Load could not read bots.json (it then returned no profiles).</summary>
    public static bool LoadFailed { get; private set; }

    public static List<BotProfile> Load()
    {
        LoadFailed = false;

        try
        {
            if (!File.Exists(FilePath))
            {
                return new List<BotProfile>();
            }

            return JsonSerializer.Deserialize<List<BotProfile>>(File.ReadAllText(FilePath), Options)
                   ?? new List<BotProfile>();
        }
        catch (Exception ex)
        {
            LoadFailed = true;
            logger.Error(ex, "Could not read {Path}", FilePath);
            return new List<BotProfile>();
        }
    }

    public static void Save(List<BotProfile> profiles)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(profiles, Options));
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not write {Path}", FilePath);
        }
    }
}
