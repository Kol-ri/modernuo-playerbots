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
    // A walk goes to its goal in legs of up to BotConfig.WalkLegTiles: ModernUO's pathfinder
    // only searches a 38-tile box, and without a path PathFollower walks in a straight line.
    private PathFollower _path;            // ModernUO's own NPC pathfinder, built for the current leg
    private Point3D _legTarget;            // Where _path leads: the goal, a leg point or a sidestep spot
    private bool _hasWalk;                 // A walk is under way (the fields below describe it)
    private Point3D _walkGoal;
    private Point3D _walkFrom;
    private long _walkStartedAt;
    private int _walkLegs;
    private bool _sidestepping;            // The current leg is the sidestep after a first give-up
    private int _goalGiveUps;              // Give-ups on this walk's goal: 1 = sidestepped, 2 = blocked
    private int _bestDist;                 // Closest the bot has been to the current leg...
    private int _ticksSinceBest;           // ...and walking thinks since; no progress for too long = give up
    private int _walkTicks;                // Thinks spent really walking this step; for the walk timeout
    private bool _noFastTravel;            // Fast travel was cancelled for this step: really walk
    private bool _waitingForGoal;          // Unwatched bot waiting for players to leave its goal
    private long _goalWatchedSince;
    private long _nextFastTravelTry;
    private int _giveUps;                  // Consecutive blocked walks; detects a truly wedged bot
    private long _nextEmbedCheck;          // When to next check the bot isn't buried in terrain
    private int _embeddedChecks;           // Consecutive checks that found it buried
    private string _pendingRescue;         // Rescue reason, waiting until no player can see the move

    // Goals this bot recently could not reach; its planners skip them until they expire.
    private readonly List<BlockedGoal> _blocked = new();

    private readonly record struct BlockedGoal(Map Map, Point3D Point, long Until);

    // Waypoint goals are scattered by up to 2 tiles each time they are picked, so a blocked
    // goal also covers points this close to it.
    private const int BlockedGoalTiles = 3;

    // Leg directions tried, in order, relative to the straight line to the goal (degrees).
    private static readonly int[] LegAngles = { 0, 30, -30, 60, -60, 90, -90, 120, -120, 150, -150, 180 };

    // Leg lengths tried when no WalkLegTiles leg in any direction can be reached.
    private static readonly int[] ShortLegTiles = { 10, 6 };

    // Where this walk's legs started, so a leg that turned away is not undone by the next.
    private readonly List<Point3D> _legStarts = new();
    private const int MaxLegStarts = 16;
    private const int BacktrackTiles = 5;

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
        _pendingRescue = null; // The terrain check finds it again if it is still needed.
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

        // A rescue teleports, so it waits, with the bot standing still, until nobody can see it.
        if (_pendingRescue != null)
        {
            if (!PlayersNear(bot.Map, bot.Location))
            {
                Rescue(bot, _pendingRescue);
            }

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
            ResetWalk();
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

    /// <summary>
    /// Moves a stuck bot somewhere it can stand: its home if that is usable, else a town
    /// spawn point on its facet, else the nearest open ground. A home that no longer has
    /// anywhere to stand (e.g. Britannia coordinates on a replaced map) is replaced.
    /// Unless <paramref name="force"/> is set (staff commands), a bot a player can see is not
    /// moved: it stands still and the rescue runs once nobody is near.
    /// </summary>
    internal void Rescue(PlayerMobile bot, string reason, bool force = false)
    {
        var map = bot.Map;
        if (map == null || map == Map.Internal)
        {
            _pendingRescue = null;
            AbortPlan();
            return;
        }

        if (!force && PlayersNear(map, bot.Location))
        {
            if (_pendingRescue == null)
            {
                LogWalk(bot, $"rescue deferred ({reason})");
            }

            _pendingRescue = reason;
            AbortPlan();
            Activity = "standing around";
            return;
        }

        _pendingRescue = null;
        LogWalk(bot, $"rescue done ({reason})");
        AbortPlan();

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
        _pendingRescue = null;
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

    /// <summary>Throw away the rest of the plan so the job planner starts fresh next tick.</summary>
    private void AbortPlan()
    {
        _plan.Clear();
        _current = null;
        _travelDoneAt = 0;
        ResetWalk();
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
        _pendingRescue = null; // Reviving moved it to a healer.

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
        CloseEnough,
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

        if (!_hasWalk)
        {
            BeginWalk(bot, step.Target);

            if (IsGoalBlocked(map, step.Target))
            {
                LogWalk(bot, "blocked (goal recently unreachable)");
                AbortPlan();
                return true;
            }
        }

        var dist = BotEconomy.Distance(bot.Location, step.Target);

        if (dist <= step.Range)
        {
            Arrived(bot, "arrived");
            return true;
        }

        // Long trip with nobody watching: skip the walk. Wait about as long as walking would
        // take (so the bot isn't in two places at once), then appear next to the goal.
        // When no player is near, this bot only "thinks" 1 tick in N (see Think), so real
        // walking would be painfully slow - and invisible anyway. Treat even short trips as
        // fast travel then; the PlayersNear checks below still guarantee nobody sees it.
        var fastTravelOver = _playersNear ? BotConfig.FarTravelTiles : 6;

        // The bot vanishes from where it stands and appears at the goal, so nobody may be near
        // either end. A watched bot really walks. An unwatched bot whose goal is watched stands
        // still and tries again later: walking unwatched is too slow (see above).
        if (!_noFastTravel && dist > fastTravelOver)
        {
            if (_travelDoneAt == 0 && !PlayersNear(bot.Map, bot.Location))
            {
                if (_waitingForGoal && Core.TickCount - _nextFastTravelTry < 0)
                {
                    return false;
                }

                if (PlayersNear(bot.Map, step.Target))
                {
                    return WaitForWatchedGoal(bot, step);
                }

                if (_waitingForGoal)
                {
                    _waitingForGoal = false;
                    LogWalk(bot, "goal clear, fast travelling");
                }

                _travelDoneAt = Math.Max(1, Core.TickCount + (long)dist * BotConfig.FarTravelMsPerTile);
            }

            if (_travelDoneAt != 0)
            {
                // Not counted against the walk timeout: a long trip waits longer than that.
                if (Core.TickCount - _travelDoneAt < 0)
                {
                    return false; // "Walking".
                }

                _travelDoneAt = 0;

                if (PlayersNear(bot.Map, bot.Location))
                {
                    _noFastTravel = true;
                    LogWalk(bot, "fast-travel cancelled (bot watched)");
                }
                else if (PlayersNear(bot.Map, step.Target))
                {
                    return WaitForWatchedGoal(bot, step);
                }
                else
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
                    Arrived(bot, "arrived (fast travel)");
                    return true;
                }
            }
        }

        // Counted in thinks spent walking, not wall-clock time: an unwatched bot thinks only
        // 1 tick in N, and its walk must not time out before its stuck check can act.
        if (++_walkTicks > Math.Max(1, BotConfig.WalkTimeoutSeconds * 1000 / Math.Max(1, BotConfig.ThinkIntervalMs)))
        {
            if (CloseEnough(bot, step.Target, step.Range))
            {
                Arrived(bot, "arrived (close enough)");
                return true;
            }

            LogWalk(bot, "gave up (timeout)");
            AbortPlan(); // Took far too long: re-plan from scratch.
            return true;
        }

        switch (WalkToward(bot, step.Target, step.Range))
        {
            case WalkResult.Arrived:
                {
                    Arrived(bot, "arrived");
                    return true;
                }
            case WalkResult.CloseEnough:
                {
                    Arrived(bot, "arrived (close enough)");
                    return true;
                }
            case WalkResult.GaveUp:
                {
                    // Couldn't get there. Don't carry on with later steps (which assume we
                    // arrived) - throw the plan away and let the planner choose again.
                    AbortPlan();
                    PauseFor(TimeSpan.FromMilliseconds(Utility.RandomMinMax(3000, 5000)));
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    private void BeginWalk(PlayerMobile bot, Point3D goal)
    {
        ResetWalk();
        _hasWalk = true;
        _walkGoal = goal;
        _walkFrom = bot.Location;
        _walkStartedAt = Core.TickCount;
    }

    private void ResetWalk()
    {
        _hasWalk = false;
        _path = null;
        _walkLegs = 0;
        _walkTicks = 0;
        _legStarts.Clear();
        _sidestepping = false;
        _goalGiveUps = 0;
        _noFastTravel = false;
        _waitingForGoal = false;
    }

    /// <summary>
    /// An unwatched bot whose goal has players near it stands still and retries fast travel
    /// every 15 s. If the goal is still watched after BotConfig.WalkTimeoutSeconds, the goal is
    /// blocked for this bot and the plan dropped. Returns true when the step is over.
    /// </summary>
    private bool WaitForWatchedGoal(PlayerMobile bot, BotStep step)
    {
        if (!_waitingForGoal)
        {
            _waitingForGoal = true;
            _goalWatchedSince = Core.TickCount;
            LogWalk(bot, "waiting (goal watched)");
        }
        else if (Core.TickCount - _goalWatchedSince >= BotConfig.WalkTimeoutSeconds * 1000L)
        {
            BlockGoal(bot.Map, step.Target);
            LogWalk(bot, "blocked (goal watched too long)");
            AbortPlan();
            PauseFor(TimeSpan.FromMilliseconds(Utility.RandomMinMax(3000, 5000)));
            return true;
        }

        _nextFastTravelTry = Core.TickCount + 15000;
        return false;
    }

    private void Arrived(PlayerMobile bot, string result)
    {
        _giveUps = 0;
        LogWalk(bot, result);
        ResetWalk();
    }

    /// <summary>
    /// Takes one step toward <paramref name="goal"/>, one leg at a time. Each leg uses
    /// ModernUO's PathFollower - the same pathfinder NPCs use - so bots route around buildings
    /// and walls. A leg with no progress for BotConfig.WalkStuckSeconds is a give-up: the
    /// first makes the bot sidestep and try again, the second blocks the goal for this bot.
    /// After three blocked walks in a row the bot is rescued (once nobody can see it).
    /// </summary>
    private WalkResult WalkToward(PlayerMobile bot, Point3D goal, int range)
    {
        if (_path == null)
        {
            SetLeg(bot, ChooseLeg(bot, goal));
        }

        var legIsGoal = !_sidestepping && _legTarget == goal;

        // Leg points only need to be reached roughly; the goal needs the step's own range.
        if (_path.Follow(legIsGoal ? range : 2))
        {
            if (legIsGoal)
            {
                return WalkResult.Arrived;
            }

            _sidestepping = false;
            SetLeg(bot, ChooseLeg(bot, goal));
            return WalkResult.Walking;
        }

        var dist = BotEconomy.Distance(bot.Location, _legTarget);

        if (dist < _bestDist)
        {
            _bestDist = dist;
            _ticksSinceBest = 0;
            return WalkResult.Walking;
        }

        // Counted in thinks, like the walk timeout: a bot thinking 1 tick in N gets N times as long.
        var stuckTicks = Math.Max(1, BotConfig.WalkStuckSeconds * 1000 / Math.Max(1, BotConfig.ThinkIntervalMs));

        return ++_ticksSinceBest < stuckTicks ? WalkResult.Walking : GiveUp(bot, goal, range);
    }

    /// <summary>A walk that stalls this near its goal has done its job: the step can go on from here.</summary>
    private static bool CloseEnough(PlayerMobile bot, Point3D goal, int range) =>
        BotEconomy.Distance(bot.Location, goal) <= range + 3;

    private WalkResult GiveUp(PlayerMobile bot, Point3D goal, int range)
    {
        _path = null;

        if (CloseEnough(bot, goal, range))
        {
            return WalkResult.CloseEnough;
        }

        if (_goalGiveUps++ == 0 && TrySidestep(bot, out var side))
        {
            _sidestepping = true;
            SetLeg(bot, side);
            LogWalk(bot, "sidestep");
            return WalkResult.Walking;
        }

        BlockGoal(bot.Map, goal);
        LogWalk(bot, "blocked");

        if (++_giveUps >= 3)
        {
            _giveUps = 0;
            Rescue(bot, "wedged after three blocked walks");
        }

        return WalkResult.GaveUp;
    }

    private void SetLeg(PlayerMobile bot, Point3D leg)
    {
        _legTarget = leg;
        _path = new PathFollower(bot, leg);
        _bestDist = BotEconomy.Distance(bot.Location, leg);
        _ticksSinceBest = 0;
        _walkLegs++;
    }

    /// <summary>
    /// The next point to walk to. Within BotConfig.WalkLegTiles that is the goal itself.
    /// Farther, it is the first standable spot the pathfinder can reach: WalkLegTiles along the
    /// line to the goal, then turned 30, 60 ... 180 degrees either side, then the same at the
    /// shorter ShortLegTiles lengths. Spots near where earlier legs of this walk started are
    /// skipped, so a bot that turned away doesn't walk straight back. If nothing passes, the
    /// straight leg (and the stuck check) it is.
    /// </summary>
    private Point3D ChooseLeg(PlayerMobile bot, Point3D goal)
    {
        var from = bot.Location;
        var legTiles = BotConfig.WalkLegTiles;
        var dist = BotEconomy.Distance(from, goal);

        if (legTiles <= 0 || dist <= legTiles)
        {
            return goal;
        }

        var map = bot.Map;

        // One tile along the line to the goal (in the same tile metric as Distance).
        var ux = (double)(goal.X - from.X) / dist;
        var uy = (double)(goal.Y - from.Y) / dist;
        var uz = (double)(goal.Z - from.Z) / dist;

        // The fallback: the straight leg, snapped to a standable spot if it has one.
        var straight = new Point3D(
            from.X + (int)Math.Round(ux * legTiles),
            from.Y + (int)Math.Round(uy * legTiles),
            from.Z + (int)Math.Round(uz * legTiles)
        );

        var found = false;
        var result = straight;

        for (var l = 0; l <= ShortLegTiles.Length && !found; l++)
        {
            var length = l == 0 ? legTiles : ShortLegTiles[l - 1];

            if (l > 0 && length >= legTiles)
            {
                continue;
            }

            var dx = ux * length;
            var dy = uy * length;
            var z = from.Z + (int)Math.Round(uz * length);

            for (var i = 0; i < LegAngles.Length; i++)
            {
                var a = LegAngles[i] * Math.PI / 180.0;
                var cos = Math.Cos(a);
                var sin = Math.Sin(a);
                var x = from.X + (int)Math.Round(dx * cos - dy * sin);
                var y = from.Y + (int)Math.Round(dx * sin + dy * cos);

                if (!BotPopulator.TryFindSpot(map, x, y, z, 3, out var leg))
                {
                    continue;
                }

                if (l == 0 && i == 0)
                {
                    straight = leg;
                    result = leg;
                }

                // A leg counts as reached within 2 tiles, so a nearer one would not move the bot.
                if (BotEconomy.Distance(from, leg) < 3 || NearEarlierLegStart(leg))
                {
                    continue;
                }

                if (new MovementPath(bot, leg).Success)
                {
                    result = leg;
                    found = true;
                    break;
                }
            }
        }

        if (!found)
        {
            LogWalk(bot, "no reachable leg, walking straight");
        }

        if (_legStarts.Count >= MaxLegStarts)
        {
            _legStarts.RemoveAt(0);
        }

        _legStarts.Add(from);
        return result;
    }

    private bool NearEarlierLegStart(Point3D p)
    {
        for (var i = 0; i < _legStarts.Count; i++)
        {
            if (BotEconomy.Distance(_legStarts[i], p) <= BacktrackTiles)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A standable spot 3-6 tiles to the left or right of the current heading.</summary>
    private bool TrySidestep(PlayerMobile bot, out Point3D spot)
    {
        var from = bot.Location;
        double hx = _legTarget.X - from.X;
        double hy = _legTarget.Y - from.Y;
        var len = Math.Sqrt(hx * hx + hy * hy);

        if (len < 0.5)
        {
            spot = default;
            return false;
        }

        var side = Utility.RandomBool() ? 1 : -1;

        for (var i = 0; i < 2; i++, side = -side)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var tiles = Utility.RandomMinMax(3, 6);
                var x = from.X + (int)Math.Round(-hy / len * tiles * side);
                var y = from.Y + (int)Math.Round(hx / len * tiles * side);

                // At least 3 tiles away: a leg counts as reached within 2, so anything nearer
                // would "arrive" without the bot moving.
                if (BotPopulator.TryFindSpot(bot.Map, x, y, from.Z, 1, out spot) &&
                    BotEconomy.Distance(from, spot) >= 3)
                {
                    return true;
                }
            }
        }

        spot = default;
        return false;
    }

    // ---- Blocked goals ------------------------------------------------------------

    /// <summary>
    /// True if this bot recently gave up on a goal at or near <paramref name="p"/>. Planners
    /// use it to pick another waypoint or spot. Expired entries are dropped here.
    /// </summary>
    public bool IsGoalBlocked(Map map, Point3D p)
    {
        var now = Core.TickCount;
        var blocked = false;

        for (var i = _blocked.Count - 1; i >= 0; i--)
        {
            var b = _blocked[i];

            if (now - b.Until >= 0)
            {
                _blocked.RemoveAt(i);
            }
            else if (b.Map == map && BotEconomy.Distance(b.Point, p) <= BlockedGoalTiles)
            {
                blocked = true;
            }
        }

        return blocked;
    }

    private void BlockGoal(Map map, Point3D goal) =>
        _blocked.Add(new BlockedGoal(map, goal, Core.TickCount + BotConfig.WalkBlockMinutes * 60000L));

    private void LogWalk(PlayerMobile bot, string result)
    {
        if (!BotConfig.WalkLog)
        {
            return;
        }

        if (_hasWalk)
        {
            logger.Information(
                "PlayerBots walk: {Name} {Result}: {From} -> {Goal}, {Legs} legs, {Seconds:F1}s, now at {Location}",
                Profile.Name, result, _walkFrom, _walkGoal, _walkLegs, (Core.TickCount - _walkStartedAt) / 1000.0, bot.Location
            );
        }
        else
        {
            logger.Information("PlayerBots walk: {Name} {Result} at {Location}", Profile.Name, result, bot.Location);
        }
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
