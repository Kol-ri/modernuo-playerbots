// =====================================================================================
//  PlayerBots / BotConfig.cs
//
//  Every tunable in one place. Edit these, then rebuild with ./publish.sh from the repo
//  root and restart (ModernUO does NOT compile scripts at start-up). Later you can move
//  them into ModernUO's configuration system
//  (see dev-docs/configuration.md) if you want to change them without rebuilding.
// =====================================================================================

namespace Server.PlayerBots;

public static class BotConfig
{
    // ---- Master switches ----------------------------------------------------------
    public const bool Enabled = true;

    /// <summary>Hard cap on how many bots the manager will run at once.</summary>
    public const int MaxBots = 1500;

    /// <summary>If above 0, the server creates bots at start-up until this many exist
    /// (never more than MaxBots). It only tops up, so restarts don't add more once the
    /// target is met. 0 = off; use [BotPopulate instead. Not const, to avoid
    /// unreachable-code warnings when it is 0.</summary>
    public static readonly int AutoPopulateTarget = 900;

    // ---- Brain tick ---------------------------------------------------------------
    /// <summary>How often each bot thinks, in ms. Bots are staggered so they don't all
    /// think on the same tick. Higher = cheaper, but jerkier movement.</summary>
    public const int ThinkIntervalMs = 400;

    /// <summary>If no real player is within this many tiles, a bot thinks this many times
    /// less often. Saves a lot of CPU when the shard is quiet. 0 disables the saving.</summary>
    public const int IdleThinkMultiplier = 10;
    public const int PlayerNearbyRange = 40;

    // ---- LLM (KoboldCpp, OpenAI-compatible endpoint) ------------------------------
    public const bool LlmEnabled = true;

    /// <summary>KoboldCpp serves an OpenAI-compatible API under /v1. Change host/port to
    /// wherever it runs (Docker on Unraid -> use the server's LAN IP or container name).</summary>
    public const string LlmBaseUrl = "http://127.0.0.1:5001/v1";

    /// <summary>KoboldCpp ignores this (it serves whatever model is loaded) but the field
    /// is required by the OpenAI format.</summary>
    public const string LlmModel = "koboldcpp";

    public const int LlmMaxTokens = 60;      // Short replies feel like UO chat.
    public const double LlmTemperature = 0.8;
    public const int LlmTimeoutSeconds = 30;

    /// <summary>Max concurrent LLM requests across ALL bots. KoboldCpp handles one
    /// generation at a time, so keep this low or replies will queue up.</summary>
    public const int LlmMaxConcurrent = 2;

    // ---- Chat behaviour -----------------------------------------------------------
    /// <summary>Bots only "hear" speech within this many tiles (matches normal UO range).</summary>
    public const int HearingRange = 12;

    /// <summary>Minimum seconds between replies from the same bot.</summary>
    public const int ReplyCooldownSeconds = 6;

    /// <summary>Fake "typing" delay: ms per character of the reply, so answers aren't instant.</summary>
    public const int TypingMsPerChar = 60;

    public const int MaxMemoryNotes = 12;

    // ---- Economy ------------------------------------------------------------------
    /// <summary>How close a bot must be to a player vendor to buy from it.</summary>
    public const int ShopRange = 2;

    // ---- Facets -------------------------------------------------------------------
    /// <summary>Which facets bots live on. Bot CPU cost depends on the NUMBER of bots, not on
    /// how many facets they are spread over, so using both is effectively free. Spawn
    /// points and waypoints marked "Both" are used on every facet listed here (towns, mines
    /// and forges sit at the same coordinates on Felucca and Trammel). Remove "Trammel" to
    /// keep bots on Felucca only.</summary>
    ///    public static readonly string[] Facets = { "Felucca", "Trammel" };
    public static readonly string[] Facets = { "Trammel" };
    // ---- Jobs: general ------------------------------------------------------------
    /// <summary>Bots freeze while no real player is online (saves CPU, and stops the economy
    /// drifting while nobody is watching). They resume when someone logs in.</summary>
    public const bool PauseWhenEmpty = true;

    /// <summary>Trips longer than this many tiles are "fast travel" if nobody can see the bot
    /// leave or arrive: the bot waits roughly the walking time, then appears at the goal.
    /// If a player is watching, the bot really walks. This is what lets bots commute to far
    /// mines and dungeons without long (and unreliable) pathfinding.</summary>
    public const int FarTravelTiles = 40;
    public const int FarTravelMsPerTile = 350;

    /// <summary>Give up a walk step (and re-plan) after this long.</summary>
    public const int WalkTimeoutSeconds = 150;

    /// <summary>How far from a bot's home to look for NPC vendors, bankers and player shops.</summary>
    public const int VendorSearchRange = 80;

    /// <summary>How far from home a waypoint (mine, forge, dungeon...) may be and still be used.</summary>
    public const int MaxWorkDistance = 800;

    /// <summary>Waypoint kinds where a bot picks at random from EVERY waypoint within
    /// MaxWorkDistance, instead of the 3 nearest to its home. Add "Dungeon" here too if you
    /// want adventurers to roam to every dungeon.</summary>
    public static readonly string[] PickFromAllWaypoints = { "Mine" };

    // ---- Jobs: economy knobs ------------------------------------------------------
    /// <summary>Scales ALL gold bots receive from NPC sales and adventurer loot. 100 = normal,
    /// 50 = half. This is your main lever for stopping bots from inflating your economy.</summary>
    public const int GoldPayoutPercent = 100;

    public const int WorkCycleSeconds = 12;      // One mining swing / craft / hunt "round"
    public const int MinerCyclesPerTrip = 12;
    public const int CrafterCyclesPerTrip = 8;
    public const int AdventurerCyclesPerTrip = 12;
    public const int AdventurerGoldMin = 10;     // Gold per hunting round (before GoldPayoutPercent)
    public const int AdventurerGoldMax = 60;

    public const int IngotsToSell = 30;          // Miner sells once it holds this many
    public const int OreToSmelt = 24;
    public const int CrafterIngotsWanted = 100;  // How many ingots a crafter buys at once
    public const int HouseDeedCost = 45000;      // What a builder pays for a house deed

    // ---- Death --------------------------------------------------------------------
    public const int ReviveDelaySeconds = 30;    // Time spent as a ghost
    public const int ReviveGoldLossPercent = 10; // Fee taken from pack gold when revived
}
