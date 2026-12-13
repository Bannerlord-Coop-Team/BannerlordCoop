using Common.Logging;
using Missions.Messages;
using Serilog;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace Missions.Battles;

public interface ISiegeGateHitApplier
{
    // False means scene registration is incomplete; native application failures must not be retried.
    bool TryApply(NetworkGateHit message, bool applyDamage);
}

public class SiegeGateHitApplier : ISiegeGateHitApplier
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeGateHitApplier>();

    public bool TryApply(NetworkGateHit message, bool applyDamage)
    {
        var gate = FindMissionObject<CastleGate>(message.GateId);
        if (gate == null) return false;

        if (applyDamage)
        {
            if (gate.DestructionComponent == null) return false;

            BatteringRam ram = null;
            var weapon = MissionWeapon.Invalid;
            if (message.WeaponItemId == null)
            {
                ram = FindMissionObject<BatteringRam>(message.RamId);
                if (ram == null) return false;
            }
            else
            {
                var item = MBObjectManager.Instance.GetObject<ItemObject>(message.WeaponItemId);
                weapon = new MissionWeapon(item, null, null);
                if (message.WeaponUsageIndex < 0 || message.WeaponUsageIndex >= weapon.WeaponsCount)
                {
                    Logger.Warning("Cannot apply gate hit from {WeaponItemId} with usage {WeaponUsageIndex}",
                        message.WeaponItemId, message.WeaponUsageIndex);
                    return true;
                }
                // DestructableComponent.OnHit discards non-ram damage from an empty weapon.
                weapon.CurrentUsageIndex = message.WeaponUsageIndex;
            }

            var frame = gate.GameEntity.GetGlobalFrame();
            // A null attacker keeps a received weapon hit out of the local capture path.
            gate.DestructionComponent.TriggerOnHit(null, message.Damage, frame.origin, frame.rotation.f, in weapon, -1, ram);
            return true;
        }

        if (message.Damage < 200 || gate.State != CastleGate.GateState.Closed) return true;
        // Vanilla stops hit reactions once the gate is destroyed, and a door without a skeleton throws on animate.
        if (gate.IsDestroyed || gate._doorSkeleton is null) return true;

        gate._door?.SetAnimationAtChannelSynched(gate.HitAnimationName, 0);
        gate._plank?.SetAnimationAtChannelSynched(gate.PlankHitAnimationName, 0);
        gate.DestructionComponent?.BurstHeavyHitParticles();
        Mission.Current.MakeSound(SoundEvent.GetEventIdFromString("event:/mission/siege/door/hit"),
            gate.GameEntity.GlobalPosition, soundCanBePredicted: false, isReliable: true, -1, -1);
        return true;
    }

    private static T FindMissionObject<T>(int id) where T : MissionObject
    {
        foreach (var missionObject in Mission.Current.MissionObjects)
        {
            if (missionObject is T match && match.Id.Id == id) return match;
        }
        return null;
    }
}
