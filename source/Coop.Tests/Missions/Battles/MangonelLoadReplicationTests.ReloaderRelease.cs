using HarmonyLib;
using Missions.Battles;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

public sealed partial class MangonelLoadReplicationTests
{
    [Fact]
    public void PickupWithNoFreePoint_ReloaderReleasedToFormationStopsWalkingToTheMachine()
    {
        var machine = New<Mangonel>();
        AccessTools.Field(typeof(RangedSiegeWeapon), "OriginalMissileItem").SetValue(machine, missile);
        SetState(machine, RangedSiegeWeapon.WeaponState.Idle);
        var load = New<StandingPointWithWeaponRequirement>();
        AccessTools.Field(typeof(UsableMissionObject), "_isDeactivated").SetValue(load, true);
        AccessTools.Field(typeof(RangedSiegeWeapon), "LoadAmmoStandingPoint").SetValue(machine, load);
        var pickup = New<StandingPoint>();
        AccessTools.Property(typeof(UsableMachine), "AmmoPickUpPoints").SetValue(machine,
            new List<StandingPoint> { pickup });
        var picker = New<Agent>();
        AccessTools.Property(typeof(Agent), "Equipment").SetValue(picker, new MissionEquipment());
        Use(picker, pickup);
        CurrentActions[picker] = ActionIndexCache.act_pickup_boulder_end;

        // The reloader that just loaded is walking back to its pilot seat, so the picker has nowhere to go.
        var seat = New<StandingPoint>();
        var reloader = New<Agent>();
        seat.AddMovingAgent(reloader);
        Movers[reloader] = seat;
        AccessTools.Field(typeof(Agent), "_formation").SetValue(reloader, New<Formation>());
        AccessTools.Field(typeof(Agent), "_detachment").SetValue(reloader, machine);
        AccessTools.Field(typeof(RangedSiegeWeapon), "ReloaderAgent").SetValue(machine, reloader);
        AccessTools.Field(typeof(RangedSiegeWeapon), "ReloaderAgentOriginalPoint").SetValue(machine, seat);

        Stub(typeof(RangedSiegeWeapon), "OnTick", nameof(BaseTick));
        Stub(typeof(WeakGameEntity), "IsVisibleIncludeParents", nameof(Active));
        Stub(typeof(RangedSiegeWeapon), "ConsumeAmmo", nameof(PickupConsume));
        Stub(typeof(Agent), nameof(Agent.EquipWeaponToExtraSlotAndWield), nameof(PickupEquip));
        Stub(typeof(Formation), nameof(Formation.AttachUnit), nameof(Attach));
        harmony.Patch(AccessTools.PropertyGetter(typeof(ScriptComponentBehavior), "GameEntity"),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(Entity)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.IsAIControlled)),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(Active)));
        harmony.CreateClassProcessor(typeof(SiegeReloaderReleasePatch)).Patch();

        AccessTools.DeclaredMethod(typeof(Mangonel), "OnTick").Invoke(machine, new object[] { 0.1f });

        Assert.Null(reloader.Detachment);
        Assert.Null(seat.MovingAgent);
    }

    private static bool Attach(Agent __0)
    {
        AccessTools.Field(typeof(Agent), "_detachment").SetValue(__0, null);
        return false;
    }
}
