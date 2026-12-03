// =====================================================================================
//  PlayerBots / BotConfig.cs
//
//  Every tunable in one place. Each value is read once at start-up from the "settings"
//  block of Distribution/Configuration/modernuo.json under the key shown in its comment
//  (e.g. "playerBots.maxBots": "500"). A missing key uses the default here. Keys are only
//  read, never written back, so modernuo.json holds just what a shard overrides.
//  Change a value, then restart; no rebuild needed. The README lists every key.
// =====================================================================================

using System;

namespace Server.PlayerBots;

public static class BotConfig
{
    private const string Prefix = "playerBots.";

    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(Prefix + key, defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(Prefix + key, defaultValue);

    private static double Double(string key, double defaultValue) => ServerConfiguration.GetSetting(Prefix + key, defaultValue);

    private static string String(string key, string defaultValue) => ServerConfiguration.GetSetting(Prefix + key, defaultValue);

    /// <summary>Comma-separated list, e.g. "Felucca,Trammel".</summary>
    private static string[] List(string key, string defaultValue) =>
        (String(key, defaultValue) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---- Master switches ----------------------------------------------------------
    /// <summary>playerBots.enabled: off = no bots start and no speech hook is installed.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>playerBots.maxBots: hard cap on how many bots [BotCreate/[BotPopulate and
    /// auto-populate will create.</summary>
    public static readonly int MaxBots = Int("maxBots", 500);

    /// <summary>playerBots.autoPopulateTarget: if above 0, the server creates bots at start-up
    /// until this many exist (never more than MaxBots). It only tops up, so restarts don't add
    /// more once the target is met. 0 = off; use [BotPopulate instead.</summary>
    public static readonly int AutoPopulateTarget = Int("autoPopulateTarget", 0);

    /// <summary>playerBots.maxActive: if above 0, only this many bots get a brain at start-up;
    /// the rest keep their body and profile but are hidden and idle until the cap is raised.
    /// Useful for a test shard that shares a large population. 0 = no cap.</summary>
    public static readonly int MaxActiveBots = Int("maxActive", 0);

    /// <summary>playerBots.devCommands: registers test-only GM commands ([GoBot).</summary>
    public static readonly bool DevCommands = Bool("devCommands", false);

    // ---- Brain tick ---------------------------------------------------------------
    /// <summary>playerBots.thinkIntervalMs: how often each bot thinks. Bots are staggered so
    /// they don't all think on the same tick. Higher = cheaper, but jerkier movement.</summary>
    public static readonly int ThinkIntervalMs = Int("thinkIntervalMs", 400);

    /// <summary>playerBots.idleThinkMultiplier: if no real player is within PlayerNearbyRange
    /// tiles, a bot thinks this many times less often. 0 disables the saving.</summary>
    public static readonly int IdleThinkMultiplier = Int("idleThinkMultiplier", 10);

    /// <summary>playerBots.playerNearbyRange (tiles): a player this near makes a bot think at full rate.</summary>
    public static readonly int PlayerNearbyRange = Int("playerNearbyRange", 40);

    /// <summary>
    /// playerBots.playerSightRange (tiles): a player this near can see a bot or a spot. Bots never
    /// appear, vanish or get moved within it (fast travel, approach spots, rescues).
    /// </summary>
    public static readonly int PlayerSightRange = Int("playerSightRange", 24);

    // ---- LLM (KoboldCpp, OpenAI-compatible endpoint) ------------------------------
    /// <summary>playerBots.llmEnabled: off makes bots fall back to canned lines. [BotLlm on|off
    /// flips it until the next restart.</summary>
    public static bool LlmEnabled = Bool("llmEnabled", true);

    /// <summary>playerBots.llmBaseUrl: KoboldCpp serves an OpenAI-compatible API under /v1.
    /// Point this at wherever it runs (from Docker, use the host's LAN IP or the container
    /// name, not 127.0.0.1).</summary>
    public static readonly string LlmBaseUrl = String("llmBaseUrl", "http://127.0.0.1:5001/v1");

    /// <summary>playerBots.llmModel: KoboldCpp ignores this (it serves whatever model is
    /// loaded) but the OpenAI request format requires the field.</summary>
    public static readonly string LlmModel = String("llmModel", "koboldcpp");

    /// <summary>playerBots.llmMaxTokens: short replies feel like UO chat.</summary>
    public static readonly int LlmMaxTokens = Int("llmMaxTokens", 60);

    /// <summary>playerBots.llmTemperature.</summary>
    public static readonly double LlmTemperature = Double("llmTemperature", 0.8);

    /// <summary>playerBots.llmTimeoutSeconds.</summary>
    public static readonly int LlmTimeoutSeconds = Int("llmTimeoutSeconds", 30);

    /// <summary>playerBots.llmMaxConcurrent: requests in flight across ALL bots. KoboldCpp
    /// generates one reply at a time, so keep this low; extra requests are dropped, not queued.</summary>
    public static readonly int LlmMaxConcurrent = Int("llmMaxConcurrent", 2);

    /// <summary>playerBots.llmBackoffSeconds: after a failed request (no server, timeout, HTTP
    /// error, bad reply) no request is sent for this long and bots use canned lines; one
    /// warning is logged per back-off. 0 = retry on every message.</summary>
    public static readonly int LlmBackoffSeconds = Int("llmBackoffSeconds", 300);

    // ---- Chat behaviour -----------------------------------------------------------
    /// <summary>playerBots.hearingRange: bots only "hear" speech within this many tiles.</summary>
    public static readonly int HearingRange = Int("hearingRange", 12);

    /// <summary>playerBots.replyCooldownSeconds: minimum time between replies from one bot.</summary>
    public static readonly int ReplyCooldownSeconds = Int("replyCooldownSeconds", 6);

    /// <summary>
    /// playerBots.chatFollowUpSeconds: a player who talks again within this long, without
    /// naming a bot, gets the answer from the bot that answered them last (if it can still hear).
    /// </summary>
    public static readonly int ChatFollowUpSeconds = Int("chatFollowUpSeconds", 30);

    /// <summary>
    /// playerBots.chatAmbientCooldownSeconds: after a bot answers a player's line that named no
    /// bot and followed no conversation, no bot answers such a line from that player for this long.
    /// </summary>
    public static readonly int ChatAmbientCooldownSeconds = Int("chatAmbientCooldownSeconds", 20);

    /// <summary>
    /// playerBots.llmBlockedWords: comma-separated words or phrases; an LLM reply containing
    /// one (as a whole word) is dropped for a canned line, like the built-in list.
    /// </summary>
    public static readonly string LlmBlockedWords = String("llmBlockedWords", "");

    /// <summary>playerBots.typingMsPerChar: fake "typing" delay per character of a reply.</summary>
    public static readonly int TypingMsPerChar = Int("typingMsPerChar", 60);

    /// <summary>playerBots.maxMemoryNotes: how many remembered events a bot keeps.</summary>
    public static readonly int MaxMemoryNotes = Int("maxMemoryNotes", 12);

    // ---- Idle life ----------------------------------------------------------------
    /// <summary>
    /// playerBots.idleLife: a bot a player can see while it waits (standing around, a deferred
    /// rescue, a watched goal) turns, glances at players, shuffles, bows or emotes now and then,
    /// and a bot that is standing or working greets a player who comes close.
    /// </summary>
    public static readonly bool IdleLife = Bool("idleLife", true);

    /// <summary>playerBots.idleWanderTiles: how far an idle bot may shuffle from the spot where its wait began.</summary>
    public static readonly int IdleWanderTiles = Int("idleWanderTiles", 2);

    /// <summary>
    /// playerBots.idleEmotePercent: chance, in percent, that an idle action is a text emote
    /// (*yawns*), at Chattiness 100; quieter bots emote less in proportion. 0 = no text emotes.
    /// </summary>
    public static readonly int IdleEmotePercent = Int("idleEmotePercent", 3);

    /// <summary>playerBots.greetRange: tiles within which a standing or working bot may greet a player.</summary>
    public static readonly int GreetRange = Int("greetRange", 5);

    /// <summary>playerBots.greetRepeatMinutes: a bot greets (or decides not to greet) the same player at most once in this long.</summary>
    public static readonly int GreetRepeatMinutes = Int("greetRepeatMinutes", 30);

    /// <summary>playerBots.greetCooldownSeconds: after any bot greets a player, no bot greets that player for this long.</summary>
    public static readonly int GreetCooldownSeconds = Int("greetCooldownSeconds", 60);

    // ---- Economy ------------------------------------------------------------------
    /// <summary>playerBots.shopRange: how close a bot must be to a player vendor to buy.</summary>
    public static readonly int ShopRange = Int("shopRange", 2);

    // ---- Facets -------------------------------------------------------------------
    /// <summary>playerBots.facets: which facets bots live on. Spawn points and waypoints marked
    /// "Both" are used on every facet listed (towns, mines and forges share coordinates on
    /// Felucca and Trammel). Bot CPU cost depends on the number of bots, not facets.</summary>
    public static readonly string[] Facets = List("facets", "Felucca,Trammel");

    private static Map _defaultFacet;

    /// <summary>The first facet in playerBots.facets that names a map: used wherever a bot,
    /// spawn point or profile has no usable facet of its own. Felucca only if no listed name
    /// is a map. Resolved on first use, because the maps do not exist yet when settings are
    /// read.</summary>
    public static Map DefaultFacet
    {
        get
        {
            if (_defaultFacet != null)
            {
                return _defaultFacet;
            }

            foreach (var name in Facets)
            {
                if (Map.TryParse(name, null, out var map) && map != null && map != Map.Internal)
                {
                    return _defaultFacet = map;
                }
            }

            // Not cached: the maps may not be loaded yet, so a later call may still find one.
            return Map.Felucca;
        }
    }

    // ---- Jobs: general ------------------------------------------------------------
    /// <summary>playerBots.disabledJobs: jobs never given to new bots, e.g. "socialite".
    /// Existing bots keep their job.</summary>
    public static readonly string[] DisabledJobs = List("disabledJobs", "");

    /// <summary>playerBots.raiseStatsOnStartup: at start-up, raise any bot's Str/Dex/Int that
    /// is below its job's starting range up to it (bots made before jobs had stats start at
    /// 0). Never lowers a stat or exceeds the stat cap.</summary>
    public static readonly bool RaiseStatsOnStartup = Bool("raiseStatsOnStartup", true);

    /// <summary>playerBots.removeOrphans: at start-up, delete orphan bot bodies (bot bodies
    /// whose profile is gone, see BotOrphans) instead of only logging them. Orphans that own a
    /// house are never deleted automatically.</summary>
    public static readonly bool RemoveOrphans = Bool("removeOrphans", false);

    /// <summary>playerBots.profileBackups: at every world save, write a timestamped copy of the
    /// bot profiles to Backups/PlayerBots and keep this many; restore the one matching the
    /// world save you roll back to. 0 = off.</summary>
    public static readonly int ProfileBackups = Int("profileBackups", 20);

    /// <summary>playerBots.pauseWhenEmpty: bots freeze while no real player is online (saves
    /// CPU, stops the economy drifting unwatched) and resume when someone logs in.</summary>
    public static readonly bool PauseWhenEmpty = Bool("pauseWhenEmpty", true);

    /// <summary>playerBots.farTravelTiles / farTravelMsPerTile: trips longer than this are
    /// "fast travel" if nobody can see the bot leave or arrive: it waits roughly the walking
    /// time, then appears at the goal. If a player is watching, the bot really walks.</summary>
    public static readonly int FarTravelTiles = Int("farTravelTiles", 40);
    public static readonly int FarTravelMsPerTile = Int("farTravelMsPerTile", 350);

    /// <summary>playerBots.walkTimeoutSeconds: give up a walk step (and re-plan) after this much
    /// walking, counted in thinks (this / thinkIntervalMs), so a bot thinking 1 tick in N gets N
    /// times as long. Fast-travel waits don't count. An unwatched bot whose goal stays watched
    /// this long blocks that goal for walkBlockMinutes.</summary>
    public static readonly int WalkTimeoutSeconds = Int("walkTimeoutSeconds", 150);

    /// <summary>playerBots.walkLegTiles: a walk to a goal farther than this is split into legs of
    /// about this many tiles, each checked with the pathfinder before it is used. The pathfinder
    /// only searches a 38-tile box, so keep it well under that. 0 = no legs.</summary>
    public static readonly int WalkLegTiles = Int("walkLegTiles", 20);

    /// <summary>playerBots.walkStuckSeconds: a walk gives up when it has not got at least one tile
    /// closer to its current leg in this long, counted in thinks like walkTimeoutSeconds.</summary>
    public static readonly int WalkStuckSeconds = Int("walkStuckSeconds", 10);

    /// <summary>playerBots.walkBlockMinutes: a goal a bot still failed to reach after a sidestep
    /// is skipped by that bot's planner for this long.</summary>
    public static readonly int WalkBlockMinutes = Int("walkBlockMinutes", 10);

    /// <summary>playerBots.walkLog: logs one line per walk outcome (arrived, sidestep, blocked,
    /// rescue...). For diagnosing pathing; noisy with many bots.</summary>
    public static readonly bool WalkLog = Bool("walkLog", false);

    /// <summary>
    /// playerBots.openDoors: bots open closed doors in their way, by player rules (never a locked
    /// door; a house door only in a house the bot owns or co-owns). Off = doors are walls to bots.
    /// </summary>
    public static readonly bool OpenDoors = Bool("openDoors", true);

    /// <summary>playerBots.vendorSearchRange: how far from home to look for NPC vendors,
    /// bankers and player shops.</summary>
    public static readonly int VendorSearchRange = Int("vendorSearchRange", 80);

    /// <summary>playerBots.maxWorkDistance: how far from home a waypoint (mine, forge,
    /// dungeon...) may be and still be used.</summary>
    public static readonly int MaxWorkDistance = Int("maxWorkDistance", 800);

    /// <summary>playerBots.pickFromAllWaypoints: waypoint kinds where a bot picks at random from
    /// every waypoint within MaxWorkDistance instead of the 3 nearest to its home.</summary>
    public static readonly string[] PickFromAllWaypoints = List("pickFromAllWaypoints", "Mine");

    /// <summary>
    /// playerBots.waypointSpreadTiles: kinds that pick among the 3 nearest waypoints (all but
    /// pickFromAllWaypoints) only consider waypoints at most this much farther than the nearest
    /// one, so a town with one hangout or forge doesn't send its bots to the next town.
    /// </summary>
    public static readonly int WaypointSpreadTiles = Int("waypointSpreadTiles", 40);

    // ---- Jobs: economy knobs ------------------------------------------------------
    /// <summary>playerBots.goldPayoutPercent: scales ALL gold bots receive from NPC sales and
    /// adventurer loot. 100 = normal. The main lever against bots inflating the economy.</summary>
    public static readonly int GoldPayoutPercent = Int("goldPayoutPercent", 100);

    /// <summary>playerBots.workCycleSeconds: one mining swing / craft / hunt "round".</summary>
    public static readonly int WorkCycleSeconds = Int("workCycleSeconds", 12);
    public static readonly int MinerCyclesPerTrip = Int("minerCyclesPerTrip", 12);
    public static readonly int CrafterCyclesPerTrip = Int("crafterCyclesPerTrip", 8);
    public static readonly int AdventurerCyclesPerTrip = Int("adventurerCyclesPerTrip", 12);

    /// <summary>playerBots.adventurerGoldMin / adventurerGoldMax: gold per hunting round,
    /// before GoldPayoutPercent.</summary>
    public static readonly int AdventurerGoldMin = Int("adventurerGoldMin", 10);
    public static readonly int AdventurerGoldMax = Int("adventurerGoldMax", 60);

    /// <summary>playerBots.ingotsToSell: a miner sells once it holds this many.</summary>
    public static readonly int IngotsToSell = Int("ingotsToSell", 30);
    public static readonly int OreToSmelt = Int("oreToSmelt", 24);

    /// <summary>playerBots.crafterIngotsWanted: how many ingots a crafter buys at once.</summary>
    public static readonly int CrafterIngotsWanted = Int("crafterIngotsWanted", 100);

    /// <summary>playerBots.mageReagentsWanted: a mage keeps this many of each of the eight
    /// reagents, restocking at an NPC shop when any falls below a quarter of it. Each hunting
    /// round uses up a couple.</summary>
    public static readonly int MageReagentsWanted = Int("mageReagentsWanted", 20);

    /// <summary>playerBots.houseDeedCost: what a builder pays for a house deed.</summary>
    public static readonly int HouseDeedCost = Int("houseDeedCost", 45000);

    // ---- Buying from player vendors -----------------------------------------------
    /// <summary>playerBots.vendorPriceMultiplier: a bot skips a player-vendor listing that costs
    /// more than this many times what an NPC shop charges for the same item (times its amount).</summary>
    public static readonly double VendorPriceMultiplier = Double("vendorPriceMultiplier", 3.0);

    /// <summary>playerBots.vendorFlatPriceCap: the most a bot pays for one listing of an item that
    /// no NPC shop sells, so it has no NPC price to compare against.</summary>
    public static readonly int VendorFlatPriceCap = Int("vendorFlatPriceCap", 500);

    /// <summary>playerBots.vendorSpendPerHour: the most gold one bot spends at player vendors in an
    /// hour. A listing over it is never bought. 0 = no limit.</summary>
    public static readonly int VendorSpendPerHour = Int("vendorSpendPerHour", 2000);

    // ---- Death --------------------------------------------------------------------
    /// <summary>playerBots.reviveDelaySeconds: time spent as a ghost.</summary>
    public static readonly int ReviveDelaySeconds = Int("reviveDelaySeconds", 30);

    /// <summary>playerBots.reviveGoldLossPercent: fee taken from pack gold when revived.</summary>
    public static readonly int ReviveGoldLossPercent = Int("reviveGoldLossPercent", 10);
}
