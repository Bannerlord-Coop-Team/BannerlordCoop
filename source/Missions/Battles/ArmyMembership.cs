using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Distinguishes any participating army from the local player's own deployment group.</summary>
public interface IArmyAgentLookup
{
    bool IsArmyAgent(Agent agent);
    bool IsArmyParty(string partyId);
    bool IsOwnArmyParty(string partyId);
    bool IsOwnArmyAgent(Agent agent);
}

public enum ArmyDeparture { Replayed, Withdrawn, Disconnected }

/// <summary>Mission participants and the current availability of their commanders.</summary>
public interface IArmyMembers : IArmyAgentLookup
{
    BattleArmy[] Armies { get; }
    BattleArmy Army { get; }
    IEnumerable<string> Departed { get; }
    IEnumerable<string> Fallen { get; }
    BattleArmy ArmyOf(string controllerId);
    BattleArmy ArmyLedBy(string leaderId);
    BattleArmy FindArmy(Agent agent);
    string PlayerController(BattleArmy army, Agent agent);
    string[] Survivors(BattleArmy army);
    string FirstSurvivor(BattleArmy army);
    bool IsDeparted(string controllerId);
    bool IsDisconnected(string controllerId);
    bool IsUnavailable(string controllerId);
    bool RecordFallen(string controllerId);
}

/// <summary>Only the roster changes participation, together with the private spawn barrier.</summary>
public interface IArmyRosterMembers : IArmyMembers
{
    void Enter(BattleArmy[] armies);
    bool Depart(string controllerId, ArmyDeparture reason);
    void Return(string controllerId);
}

/// <summary>Campaign membership stays fixed during the battle, even when a player leaves or falls.</summary>
public sealed class ArmyMembership : IArmyRosterMembers
{
    private readonly IBattleSession session;
    private readonly IPlayerManager players;
    private readonly Dictionary<string, ArmyDeparture> departed = new();
    private readonly HashSet<string> fallen = new();

    public BattleArmy[] Armies { get; private set; } = Array.Empty<BattleArmy>();
    public BattleArmy Army { get; private set; }
    public IEnumerable<string> Departed => departed.Keys;
    public IEnumerable<string> Fallen => fallen;

    public ArmyMembership(IBattleSession session, IPlayerManager players)
    {
        this.session = session;
        this.players = players;
    }

    public void Enter(BattleArmy[] armies)
    {
        Armies = armies;
        Army = ArmyOf(session.OwnControllerId);
    }

    public BattleArmy ArmyOf(string controllerId) => Armies.FirstOrDefault(a => a.Controllers.Contains(controllerId));
    public BattleArmy ArmyLedBy(string leaderId) => Armies.FirstOrDefault(a => a.LeaderId == leaderId);
    public bool IsUnavailable(string controllerId) => IsDeparted(controllerId) || fallen.Contains(controllerId);
    public bool RecordFallen(string controllerId) => fallen.Add(controllerId);
    public void Return(string controllerId) => departed.Remove(controllerId);

    public bool IsArmyParty(string partyId) => Armies.Any(a => a.MapEventPartyIds.Contains(partyId));

    public bool IsOwnArmyParty(string partyId) => Army != null && Army.MapEventPartyIds.Contains(partyId);

    public bool IsOwnArmyAgent(Agent agent) => Army != null && Army.Contains(agent);

    public string PlayerController(BattleArmy army, Agent agent)
    {
        if (agent?.Character is not CharacterObject character || !character.IsHero) return null;
        if (!players.TryGetPlayer(character.HeroObject, out var player)) return null;
        return army.Controllers.Contains(player.ControllerId) ? player.ControllerId : null;
    }

    public BattleArmy FindArmy(Agent agent)
    {
        foreach (var army in Armies)
            if (army.Contains(agent)) return army;
        return null;
    }

    public bool IsArmyAgent(Agent agent) => agent != null && FindArmy(agent.IsMount ? agent.RiderAgent : agent) != null;

    public bool IsDeparted(string controllerId) => departed.ContainsKey(controllerId);

    public bool IsDisconnected(string controllerId) =>
        departed.TryGetValue(controllerId, out var reason) && reason == ArmyDeparture.Disconnected;

    public string[] Survivors(BattleArmy army) => army.Controllers.Where(id => !IsDeparted(id)).ToArray();

    public string FirstSurvivor(BattleArmy army) => army.Controllers.FirstOrDefault(id => !IsDeparted(id));

    public bool Depart(string controllerId, ArmyDeparture reason)
    {
        if (ArmyOf(controllerId) == null) return false;
        if (departed.TryGetValue(controllerId, out var previous))
        {
            // A plan can report an absence before the server confirms the disconnect.
            bool confirmsReplayedAbsence = previous == ArmyDeparture.Replayed && reason == ArmyDeparture.Disconnected;
            if (!confirmsReplayedAbsence) return false;
            departed[controllerId] = reason;
            return true;
        }
        departed.Add(controllerId, reason);
        return true;
    }
}
