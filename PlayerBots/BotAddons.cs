// =====================================================================================
//  PlayerBots / BotAddons.cs
//
//  The extension point for optional add-ons (e.g. PlayerBots.Parties). An add-on
//  implements IBotAddon and calls BotAddons.Register from its own Configure(). The core
//  only ever calls through this interface, so it builds and runs with no add-on present.
// =====================================================================================

using System.Collections.Generic;
using Server.Mobiles;

namespace Server.PlayerBots;

public interface IBotAddon
{
    /// <summary>Name used in the start-up log.</summary>
    string Name { get; }

    /// <summary>True if bots may be invited to parties (ModernUO's party checks consult
    /// <see cref="BotManager.AcceptsPartyInvites"/>).</summary>
    bool AcceptsPartyInvites => false;

    /// <summary>Runs on each think of a living bot that is not under an add-on's control,
    /// before the idle and pause checks. Return true to take this tick from the job.</summary>
    bool OnThink(BotBrain brain, PlayerMobile bot) => false;

    /// <summary>Player speech heard by the bot system, before bots chat about it. Return true
    /// if the add-on consumed it.</summary>
    bool OnSpeech(Mobile speaker, string text) => false;

    /// <summary>The brain is stopping because its bot is deleted or retired.</summary>
    void OnBrainStopped(BotBrain brain)
    {
    }

    /// <summary>Extra text for [BotList, or null.</summary>
    string Describe(BotBrain brain) => null;
}

public static class BotAddons
{
    private static readonly List<IBotAddon> _addons = new();

    internal static IReadOnlyList<IBotAddon> All => _addons;

    /// <summary>Call from the add-on's Configure(); the core starts bots in Initialize().</summary>
    public static void Register(IBotAddon addon)
    {
        if (!_addons.Contains(addon))
        {
            _addons.Add(addon);
        }
    }
}
