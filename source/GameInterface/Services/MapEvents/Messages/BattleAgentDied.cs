using Coop.Api.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>
/// Local event raised when an authoritative agent is removed as killed or unconscious in a coop field battle.
/// </summary>
public record BattleAgentDied : IEvent
{
    public Agent Agent { get; }
    public Agent AffectorAgent { get; }

    /// <summary>True when the agent fell unconscious (wounded) rather than being killed outright.</summary>
    public bool Wounded { get; }
    public int InflictedDamage { get; }
    public BoneBodyPartType VictimBodyPart { get; }

    /// <summary>True when the owner's damage and body part replace the peer's local kill-feed blow.</summary>
    public bool HasKillFeedContext { get; }

    public BattleAgentDied(
        Agent agent,
        Agent affectorAgent,
        bool wounded,
        int inflictedDamage = 0,
        BoneBodyPartType victimBodyPart = default,
        bool hasKillFeedContext = false)
    {
        Agent = agent;
        AffectorAgent = affectorAgent;
        Wounded = wounded;
        InflictedDamage = inflictedDamage;
        VictimBodyPart = victimBodyPart;
        HasKillFeedContext = hasKillFeedContext;
    }
}
