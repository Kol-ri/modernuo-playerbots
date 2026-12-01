// =====================================================================================
//  PlayerBots / BotBrain.cs
//
//  One BotBrain per bot. It owns:
//    - a queue of STEPS (see BotPlan.cs) that make up what the bot is doing
//    - a repeating timer that "thinks" every BotConfig.ThinkIntervalMs
//    - death handling (ghost for a while, then revived at a healer)
//    - the chat logic (hear speech -> ask the LLM -> say the reply)
//
//  The brain does NOT decide what to do - BotJobs.PlanNext() does that, whenever the step
//  queue runs dry. The brain just executes steps and handles walking.
//
//  Brains are NOT saved. They are rebuilt from bots.json each time the server starts;
//  only the PlayerMobile body is saved by ModernUO. A restart simply makes each bot plan
//  afresh.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Text;
using Server.Logging;
using Server.Mobiles;

namespace Server.PlayerBots;

public sealed class BotBrain
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotBrain));

    private static readonly string[] CannedReplies =
    {
        "hail", "well met", "aye", "heh", "gm anyone about?", "need to restock soon", "lovely day"
    };

    public BotProfile Profile { get; }

    private readonly Serial _serial;
    private TimerExecutionToken _timer;

    // ---- Plan execution -----------------------------------------------------------
    private readonly Queue<BotStep> _plan = new();
    private BotStep _current;
    private long _stepStart;
    private long _nextWorkTick;
    private long _travelDoneAt;            // Non-zero while "fast travelling" a long trip

    // ---- Walking ------------------------------------------------------------------
    private int _stuckTicks;               // Ticks without making any progress; used to give up
    private PathFollower _path;            // ModernUO's own NPC pathfinder (routes around buildings)
    private Point3D _pathGoal;             // The goal _path was built for
    private Point3D _lastLocation;         // Where we were last tick, to detect "no progress"
    private int _giveUps;                  // Consecutive failed walks; detects a truly wedged bot
    private long _nextEmbedCheck;          // When to next check the bot isn't buried in terrain
    private int _embeddedChecks;           // Consecutive checks that found it buried

    // Goals with nowhere to stand (a waypoint inside rock): warned about once each.
    private static readonly HashSet<Point3D> _badGoalsWarned = new();

    // Tick-count comparisons must use subtraction (see ModernUO tick-count rules): "now - deadline >= 0".
    private long _pauseUntil;
    private long _nextReplyAt;
    private long _nextShopAt;
    private long _deadSince;

    private bool _playersNear = true;
    private int _skipTicks;

    // ---- State shared with BotJobs ------------------------------------------------

    /// <summary>What the bot is doing right now, in plain English. Used in the LLM prompt.</summary>
    public string Activity { get; private set; } = "standing around";

    /// <summary>Tick count until which a crafter should stop trying to buy ingots (shop empty).</summary>
    public long IngotShortageUntil;

    /// <summary>Tick count until which a mage should stop trying to buy reagents (no shop, or empty).</summary>
    public long ReagentShortageUntil = Core.TickCount;

    /// <summary>Set once a planner has logged a configuration warning, so logs don't flood.</summary>
    public bool WarnedOnce;

    /// <summary>Set while an add-on (e.g. a party companion) drives the bot instead of the job.
    /// The add-on runs its own timer, death included; the job think loop stands aside.</summary>
    public bool IsControlled { get; private set; }

    public Point3D Home => new(Profile.HomeX, Profile.HomeY, Profile.HomeZ);

    public bool ShopDue => Core.TickCount - _nextShopAt >= 0;

    public void DelayShopping(TimeSpan time) => _nextShopAt = Core.TickCount + (long)time.TotalMilliseconds;

    public void PauseFor(TimeSpan time) => _pauseUntil = Core.TickCount + (long)time.TotalMilliseconds;

    public BotBrain(BotProfile profile)
    {
        Profile = profile;
        _serial = (Serial)profile.Serial;
    }

    /// <summary>The body. Null if it was deleted (e.g. by a GM).</summary>
    public PlayerMobile Body => World.FindMobile(_serial) as PlayerMobile;

    // ---- Lifecycle ----------------------------------------------------------------

    public void Start(int staggerMs)
    {
        // Stagger the first tick so 50 bots don't all think on the same server tick.
        Timer.StartTimer(
            TimeSpan.FromMilliseconds(staggerMs),
            TimeSpan.FromMilliseconds(BotConfig.ThinkIntervalMs),
            Think,
            out _timer
        );
    }

    public void Stop()
    {
        _timer.Cancel(); // Always cancel timers when an owner goes away.

        foreach (var addon in BotAddons.All)
        {
            addon.OnBrainStopped(this);
        }

        IsControlled = false;
    }

    /// <summary>An add-on takes over the bot. <paramref name="activity"/> feeds the LLM prompt.</summary>
    public void TakeControl(string activity)
    {
        AbortPlan();
        IsControlled = true;
        Activity = activity;
    }

    /// <summary>Back to the job: the planner starts fresh on the next think.</summary>
    public void ReleaseControl()
    {
        if (!IsControlled)
        {
            return;
        }

        IsControlled = false;
        AbortPlan();
        _giveUps = 0;
        Activity = "standing around";
    }

    // ---- The think loop -----------------------------------------------------------

    private void Think()
    {
        var bot = Body;

        if (bot == null || bot.Deleted)
        {
            Stop();
            return;
        }

        if (IsControlled)
        {
            return;
        }

        if (!bot.Alive)
        {
            HandleDeath(bot);
            return;
        }

        _deadSince = 0;

        // Before the idle/pause checks: whatever an add-on reacts to (a party invite, say)
        // comes from a player who is online and nearby.
        foreach (var addon in BotAddons.All)
        {
            if (addon.OnThink(this, bot))
            {
                return;
            }
        }

        // Nobody online: freeze. Saves CPU and keeps the economy from running unwatched.
        if (BotConfig.PauseWhenEmpty && BotManager.PlayersOnline == 0)
        {
            return;
        }

        // Every 30 s: is the bot standing somewhere it can't fit (inside a mountain or a
        // wall)? Two checks in a row = really stuck, so move it out.
        if (Core.TickCount - _nextEmbedCheck >= 0)
        {
            _nextEmbedCheck = Core.TickCount + 30000;

            if (bot.Map != null && bot.Map != Map.Internal && !bot.Map.CanFit(bot.X, bot.Y, bot.Z, 16, false, false))
            {
                if (++_embeddedChecks >= 2)
                {
                    _embeddedChecks = 0;
                    Rescue(bot, "stuck inside terrain");
                }
            }
            else
            {
                _embeddedChecks = 0;
            }
        }

        // Save CPU: if no real player is anywhere near, think only 1 tick in N.
        if (BotConfig.IdleThinkMultiplier > 0 && ++_skipTicks >= BotConfig.IdleThinkMultiplier)
        {
            _skipTicks = 0;
            _playersNear = PlayersNear(bot.Map, bot.Location);
        }

        if (!_playersNear && _skipTicks != 0)
        {
            return;
        }

        if (Core.TickCount - _pauseUntil < 0)
        {
            return; // Taking a breather.
        }

        try
        {
            RunPlan(bot);
        }
        catch (Exception ex)
        {
            // One bad step must never kill the timer or spam the console forever.
            logger.Error(ex, "PlayerBots: {Name} failed while '{Activity}'", Profile.Name, Activity);
            AbortPlan();
            PauseFor(TimeSpan.FromSeconds(15));
        }
    }

    private void RunPlan(PlayerMobile bot)
    {
        if (_current == null)
        {
            if (_plan.Count == 0)
            {
                BotJobs.PlanNext(this, bot, _plan);

                if (_plan.Count == 0)
                {
                    _plan.Enqueue(BotStep.Wait("standing around", Utility.RandomMinMax(5000, 15000)));
                }
            }

            _current = _plan.Dequeue();
            _stepStart = Core.TickCount;
            _nextWorkTick = _stepStart;
            _travelDoneAt = 0;
            _path = null;
            Activity = _current.Description;
        }

        if (StepFinished(bot, _current))
        {
            _current = null;
        }
    }

    /// <summary>Runs one tick of a step. Returns true when the step is complete.</summary>
    private bool StepFinished(PlayerMobile bot, BotStep step)
    {
        switch (step.Kind)
        {
            case StepKind.Walk:
                {
                    if (Core.TickCount - _stepStart > BotConfig.WalkTimeoutSeconds * 1000L)
                    {
                        AbortPlan(); // Took far too long: re-plan from scratch.
                        return true;
                    }

                    return StepWalk(bot, step);
                }
            case StepKind.Work:
                {
                    if (Core.TickCount - _nextWorkTick >= 0)
                    {
                        step.OnTick?.Invoke(bot);
                        _nextWorkTick = Core.TickCount + step.TickMs;
                    }

                    if (Core.TickCount - _stepStart >= step.DurationMs)
                    {
                        step.Action?.Invoke(bot);
                        return true;
                    }

                    return false;
                }
            case StepKind.Do:
                {
                    step.Action?.Invoke(bot);
                    return true;
                }
            default: // Wait
                {
                    return Core.TickCount - _stepStart >= step.DurationMs;
                }
        }
    }

    /// <summary>Throw away the rest of the plan so the job planner starts fresh next tick.</summary>
    /// <summary>
    /// Moves a stuck bot somewhere it can stand: its home if that is usable, else a town
    /// spawn point on its facet, else the nearest open ground. A home that no longer has
    /// anywhere to stand (e.g. Britannia coordinates on a replaced map) is replaced.
    /// </summary>
    internal void Rescue(PlayerMobile bot, string reason)
    {
        AbortPlan();

        var map = bot.Map;
        if (map == null || map == Map.Internal)
        {
            return;
        }

        var homeUsable = Profile.HomeMap.Equals(map.Name, StringComparison.OrdinalIgnoreCase) &&
                         BotPopulator.TryFindNearestSpot(map, Home, 3, out _);

        Point3D spot;
        if ((homeUsable && BotPopulator.TryFindNearestSpot(map, Home, 3, out spot)) ||
            BotPopulator.TryPickSpawnSpot(map, out spot) ||
            BotPopulator.TryFindNearestSpot(map, bot.Location, 12, out spot))
        {
            if (!homeUsable && BotPopulator.TryPickSpawnSpot(map, out var newHome))
            {
                SetHome(map, newHome);
            }

            logger.Information("PlayerBots: {Name} was {Reason} at {Location}; moved to {Spot}", Profile.Name, reason, bot.Location, spot);
            bot.MoveToWorld(spot, map);
        }
        else
        {
            logger.Warning("PlayerBots: {Name} is {Reason} at {Location} and no free spot was found nearby or at a spawn point", Profile.Name, reason, bot.Location);
        }
    }

    /// <summary>Gives the bot a new home spot (used by Rescue and [BotResetFacet).</summary>
    internal void SetHome(Map map, Point3D home, bool save = true)
    {
        Profile.HomeMap = map.Name;
        Profile.HomeX = home.X;
        Profile.HomeY = home.Y;
        Profile.HomeZ = home.Z;

        if (save)
        {
            BotManager.SaveProfiles();
        }
    }

    /// <summary>Gives the bot a new home and moves it there, dropping whatever it was doing.</summary>
    internal void Relocate(Map map, Point3D spot)
    {
        AbortPlan();
        _giveUps = 0;
        _embeddedChecks = 0;
        SetHome(map, spot, false);
        Body?.MoveToWorld(spot, map);
    }

    private void BadGoal(Point3D target, Map map)
    {
        bool first;
        lock (_badGoalsWarned)
        {
            first = _badGoalsWarned.Add(target);
        }

        if (first)
        {
            logger.Warning(
                "PlayerBots: {Name} ({Activity}): nowhere to stand at {Target} on {Map} - a waypoint or home there is probably outdated. Check [BotListWaypoints or run [BotResetFacet {Facet}",
                Profile.Name, Activity, target, map?.Name, map?.Name
            );
        }
    }

    private void AbortPlan()
    {
        _plan.Clear();
        _current = null;
        _path = null;
        _travelDoneAt = 0;
    }

    // ---- Death --------------------------------------------------------------------

    private void HandleDeath(PlayerMobile bot)
    {
        if (_deadSince == 0)
        {
            _deadSince = Math.Max(1, Core.TickCount);
            Activity = "dead";
            AbortPlan();
            return;
        }

        if (Core.TickCount - _deadSince < BotConfig.ReviveDelaySeconds * 1000L)
        {
            return; // Still a ghost.
        }

        BotEconomy.ReviveAtHealer(bot, Profile);
        _deadSince = 0;

        // The planner only resets this when it next plans, which waits for a player to log in.
        Activity = "standing around";
        Profile.Remember("Was killed and had to be resurrected.");
        PauseFor(TimeSpan.FromSeconds(5));
    }

    // ---- Movement -----------------------------------------------------------------

    private enum WalkResult
    {
        Walking,
        Arrived,
        GaveUp,
    }

    private bool StepWalk(PlayerMobile bot, BotStep step)
    {
        var map = step.Map ?? bot.Map;

        // Different facet: just move. (Planners don't normally do this.)
        if (map != bot.Map)
        {
            if (BotPopulator.TryFindNearestSpot(map, step.Target, Math.Max(2, step.Range), out var there))
            {
                bot.MoveToWorld(there, map);
            }
            else
            {
                BadGoal(step.Target, map);
                AbortPlan();
            }

            return true;
        }

        var dist = BotEconomy.Distance(bot.Location, step.Target);

        if (dist <= step.Range)
        {
            return true;
        }

        // Long trip with nobody watching: skip the walk. Wait about as long as walking would
        // take (so the bot isn't in two places at once), then appear next to the goal.
        // When no player is near, this bot only "thinks" 1 tick in N (see Think), so real
        // walking would be painfully slow - and invisible anyway. Treat even short trips as
        // fast travel then; the PlayersNear checks below still guarantee nobody sees it.
        var fastTravelOver = _playersNear ? BotConfig.FarTravelTiles : 6;

        if (dist > fastTravelOver)
        {
            if (_travelDoneAt == 0 && !PlayersNear(bot.Map, bot.Location) && !PlayersNear(bot.Map, step.Target))
            {
                _travelDoneAt = Math.Max(1, Core.TickCount + (long)dist * BotConfig.FarTravelMsPerTile);
            }

            if (_travelDoneAt != 0)
            {
                if (Core.TickCount - _travelDoneAt < 0)
                {
                    return false; // "Walking".
                }

                _travelDoneAt = 0;

                // Someone arrived at the destination meanwhile? Then walk the normal way from here.
                if (!PlayersNear(bot.Map, step.Target))
                {
                    if (!BotPopulator.TryFindSpot(bot.Map, step.Target.X, step.Target.Y, step.Target.Z, Math.Max(1, step.Range), out var spot) &&
                        !BotPopulator.TryFindNearestSpot(bot.Map, step.Target, Math.Max(2, step.Range), out spot))
                    {
                        // Nowhere to stand at the goal - e.g. a waypoint now inside a mountain.
                        // Never teleport into it; drop the plan and let the planner pick again.
                        BadGoal(step.Target, bot.Map);
                        AbortPlan();
                        PauseFor(TimeSpan.FromSeconds(10));
                        return true;
                    }

                    bot.MoveToWorld(spot, bot.Map);
                    return true;
                }
            }
        }

        switch (WalkToward(bot, step.Target, step.Range))
        {
            case WalkResult.Arrived:
                {
                    return true;
                }
            case WalkResult.GaveUp:
                {
                    // Couldn't get there. Don't carry on with later steps (which assume we
                    // arrived) - throw the plan away and let the planner choose again.
                    AbortPlan();
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    /// <summary>
    /// Takes one step toward <paramref name="goal"/>. Uses ModernUO's PathFollower - the same
    /// pathfinder NPCs use - so bots route around buildings and walls. If a bot makes no
    /// progress for ~8 seconds it gives up; after three give-ups in a row it is returned to
    /// its home spot so it can never be permanently wedged in geometry.
    /// </summary>
    private WalkResult WalkToward(PlayerMobile bot, Point3D goal, int range)
    {
        // One PathFollower per goal. Rebuild it only when the goal changes.
        if (_path == null || _pathGoal != goal)
        {
            _path = new PathFollower(bot, goal);
            _pathGoal = goal;
            _stuckTicks = 0;
            _lastLocation = bot.Location;
        }

        if (_path.Follow(range))
        {
            _giveUps = 0;
            _path = null;
            return WalkResult.Arrived;
        }

        if (bot.Location == _lastLocation)
        {
            if (++_stuckTicks > 20)
            {
                _stuckTicks = 0;
                _path = null;

                if (++_giveUps >= 3)
                {
                    _giveUps = 0;
                    Rescue(bot, "wedged after three failed walks");
                }

                return WalkResult.GaveUp;
            }
        }
        else
        {
            _stuckTicks = 0;
            _lastLocation = bot.Location;
        }

        return WalkResult.Walking;
    }

    // ---- Queries (spatial queries only - never iterate World.Mobiles) ---------------

    /// <summary>Is a real player (one with a client) within BotConfig.PlayerNearbyRange of this spot?</summary>
    private static bool PlayersNear(Map map, Point3D location)
    {
        if (map == null || map == Map.Internal)
        {
            return false;
        }

        // Real players have a NetState; bots do not.
        foreach (var m in map.GetMobilesInRange<PlayerMobile>(location, BotConfig.PlayerNearbyRange))
        {
            if (m.NetState != null)
            {
                return true;
            }
        }

        return false;
    }

    // ---- Chat ---------------------------------------------------------------------

    /// <summary>
    /// Called by BotManager when someone within hearing range speaks.
    /// Runs on the game thread.
    /// </summary>
    public void OnHeard(Mobile speaker, string text)
    {
        var bot = Body;

        if (bot == null || !bot.Alive || speaker == bot)
        {
            return;
        }

        // Cooldown so a bot can't be spammed into replying 20 times a second.
        if (Core.TickCount - _nextReplyAt < 0)
        {
            return;
        }

        // Always answer if our name was said; otherwise roll against Chattiness.
        var addressed = text.Contains(Profile.Name, StringComparison.OrdinalIgnoreCase);

        if (!addressed && Utility.Random(100) >= Profile.Chattiness)
        {
            return;
        }

        _nextReplyAt = Core.TickCount + BotConfig.ReplyCooldownSeconds * 1000L;

        // Capture plain strings NOW, on the game thread. The LLM call must not read game state.
        var system = BuildSystemPrompt(bot);
        var user = $"{speaker.Name} says: {text}";
        var botSerial = bot.Serial;
        var speakerSerial = speaker.Serial;

        BotLlm.RequestReply(system, user, reply => DeliverReply(botSerial, speakerSerial, user, reply));
    }

    /// <summary>Back on the game thread. Re-check everything: the world has moved on.</summary>
    private void DeliverReply(Serial botSerial, Serial speakerSerial, string heardLine, string reply)
    {
        var bot = World.FindMobile(botSerial) as PlayerMobile;

        if (bot == null || bot.Deleted || !bot.Alive)
        {
            return;
        }

        // LLM failed or timed out -> fall back to a canned line so the bot isn't silent.
        reply ??= CannedReplies[Utility.Random(CannedReplies.Length)];

        // Fake typing time so the answer isn't instant.
        var delay = TimeSpan.FromMilliseconds(Math.Min(reply.Length * BotConfig.TypingMsPerChar, 6000));

        Timer.StartTimer(delay, () =>
        {
            if (!bot.Deleted && bot.Alive)
            {
                bot.Say(reply);
            }
        });

        // Short memory note so later conversations can refer back to this one.
        var speaker = World.FindMobile(speakerSerial);
        if (speaker != null)
        {
            Profile.Remember($"Talked with {speaker.Name}.");
        }
    }

    /// <summary>
    /// The system prompt is where realism is made. Add anything that helps the model stay
    /// in character: time of day, weather, who is standing nearby, how much gold it has,
    /// what it just bought. Keep it short - small local models get confused by long
    /// prompts, and shorter prompts are faster.
    /// </summary>
    private string BuildSystemPrompt(PlayerMobile bot)
    {
        var sb = new StringBuilder(); // OK here: this is cold-path, not per-tick game code.

        sb.Append("You are ").Append(Profile.Name).Append(", a player in the online game Ultima Online. ");
        sb.Append(Profile.Persona).Append(' ');
        sb.Append("Your trade is ").Append(Profile.Job).Append(". ");
        sb.Append("Right now you are at ").Append(bot.Region?.Name ?? "an unknown place");
        sb.Append(" and you are ").Append(Activity).Append(". ");

        if (Profile.Memory.Count > 0)
        {
            sb.Append("Things you remember: ").Append(string.Join(" ", Profile.Memory)).Append(' ');
        }

        sb.Append("Reply with ONE short in-character chat line (under 15 words). ");
        sb.Append("No quotation marks, no actions in asterisks, no emojis. ");
        sb.Append("Never say you are an AI or a bot. Never describe the game from outside.");

        return sb.ToString();
    }
}
