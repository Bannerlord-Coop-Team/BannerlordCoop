using Coop.Api.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Local request to apply an agent's melee hit to the battle host's castle gate.</summary>
public record GateHitByWeapon(CastleGate Gate, Agent Hitter, MissionWeapon Weapon, int Damage) : IEvent;
