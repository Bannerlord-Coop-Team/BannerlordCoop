using SandBox.Missions.MissionLogics;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations;

/// <summary>The active location controller owns the fight for the lifetime of this mission.</summary>
public interface ILocationFightSource
{
    ILocationFight Fight { get; }
}

/// <summary>Lets the vanilla start and interaction patches consult this mission's pending or active fight.</summary>
public interface ILocationFight
{
    bool Busy { get; }
    bool Starting { get; }
    bool CollectingAlley { get; }
    void Challenge(Alley alley, Action openingHit = null);

    /// <summary>Undo caller setup or retry on a later tick. The end delegate identifies the attempt and is never invoked for refusal.</summary>
    event Action<MissionFightHandler.OnFightEndDelegate> StartRefused;

    /// <summary>Forget this caller's pending start without firing either callback. An active fight continues.</summary>
    void WithdrawPending(MissionFightHandler.OnFightEndDelegate endFight);

    /// <summary>Cancel this caller's pending or granted fight without reporting a win or loss.</summary>
    void Cancel(MissionFightHandler.OnFightEndDelegate endFight);

    bool CanHit(Agent attacker, Agent victim);
    void Request(List<Agent> allies, List<Agent> enemies,
        Action<MissionFightHandler.OnFightEndDelegate> start, MissionFightHandler.OnFightEndDelegate finish);
}
