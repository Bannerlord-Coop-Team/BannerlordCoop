using SandBox.Missions.MissionLogics;
using System;
using System.Collections.Generic;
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
    bool CanHit(Agent attacker, Agent victim);
    void Request(List<Agent> allies, List<Agent> enemies,
        Action<MissionFightHandler.OnFightEndDelegate> start, MissionFightHandler.OnFightEndDelegate finish);
}
