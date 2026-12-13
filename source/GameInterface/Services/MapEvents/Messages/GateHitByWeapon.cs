using Common.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Local event for a melee strike that damaged a castle gate.</summary>
public record GateHitByWeapon(CastleGate Gate, Agent Hitter, MissionWeapon Weapon, int Damage) : IEvent;
