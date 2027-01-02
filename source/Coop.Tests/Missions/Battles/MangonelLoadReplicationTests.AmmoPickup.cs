using Common;
using Common.Messaging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions;
using Missions.Agents.Messages;
using Missions.Battles;
using Missions.Messages;
using Moq;
using ProtoBuf;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

public sealed partial class MangonelLoadReplicationTests
{
    private (SiegeMachineStateReplicator Sut, CoopAgentInfo Info, RangedSiegeWeapon Machine, Mock<IBattleNetwork> Network)
        SupplyReplica(string own, Guid? pickerId = null, string agentOwner = "loader", bool trebuchet = false)
    {
        var replica = Replica(own, pickerId, agentOwner);
        RangedSiegeWeapon machine = replica.Machine;
        if (trebuchet)
        {
            machine = New<Trebuchet>();
            AccessTools.Property(typeof(MissionObject), "Id").SetValue(machine, replica.Machine.Id);
            AccessTools.Field(typeof(RangedSiegeWeapon), "OriginalMissileItem").SetValue(machine, missile);
            AccessTools.Field(typeof(RangedSiegeWeapon), "LoadAmmoStandingPoint").SetValue(machine, Point(replica.Machine));
            Field<Dictionary<int, UsableMachine>>(replica.Sut, "machinesById")[machine.Id.Id] = machine;
            Field<List<UsableMachine>>(replica.Sut, "machines")[0] = machine;
        }
        var session = Mock.Get(Field<IBattleSession>(replica.Sut, "session"));
        session.SetupGet(s => s.HostControllerId).Returns("host");
        session.SetupGet(s => s.IsLocalHost).Returns(own == "host");
        session.Setup(s => s.IsHostController("host")).Returns(true);
        var registry = Mock.Get(Field<INetworkAgentRegistry>(replica.Sut, "agentRegistry"));
        registry.Setup(r => r.IsLocallyControlled(replica.Info.Agent)).Returns(own == agentOwner);
        replica.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot] = default;
        var pickup = New<StandingPoint>();
        AccessTools.Property(typeof(MissionObject), "Id").SetValue(pickup, new MissionObjectId(1400, false));
        AccessTools.Property(typeof(UsableMachine), "AmmoPickUpPoints").SetValue(machine,
            new List<StandingPoint> { pickup });
        machine.StartingAmmoCount = 2;
        AccessTools.Property(typeof(RangedSiegeWeapon), "AmmoCount").SetValue(machine, 1);
        AccessTools.Property(typeof(RangedSiegeWeapon), "HasAmmo").SetValue(machine, true);
        AccessTools.Field(typeof(SiegeMachineStateReplicator), "trackedMission").SetValue(replica.Sut, mission.Instance);
        AccessTools.Field(typeof(SiegeMachineStateReplicator), "trackedObjectCount").SetValue(replica.Sut, 0);
        Stub(typeof(RangedSiegeWeapon), "UpdateAmmoMesh", nameof(Skip));
        Stub(typeof(SiegeWeapon), "SetForcedUse", nameof(Skip));
        Stub(typeof(Agent), nameof(Agent.EquipWeaponToExtraSlotAndWield), nameof(PickupEquip));
        Use(replica.Info.Agent, pickup);
        return (replica.Sut, replica.Info, machine, replica.Network);
    }

    private static NetworkMangonelAmmoPickup RequestPickup(SiegeMachineStateReplicator sut, CoopAgentInfo info, RangedSiegeWeapon machine)
    {
        var pickup = new MangonelAmmoPickup(info.Agent, machine, info.Agent.CurrentlyUsedGameObject as StandingPoint);
        AccessTools.Method(typeof(SiegeMachineStateReplicator), "HandleMangonelAmmoPickup").Invoke(sut,
            new object[] { new MessagePayload<MangonelAmmoPickup>(machine, pickup) });
        return Field<Dictionary<Guid, NetworkMangonelAmmoPickup>>(sut, "localMangonelPickups")[info.AgentId];
    }

    private static NetworkMangonelAmmoPickup Decision(Mock<IBattleNetwork> network, Guid requestId) =>
        network.Invocations.SelectMany(i => i.Arguments).OfType<NetworkMangonelAmmoPickup>()
            .Last(m => m.RequestId == requestId && m.Phase != MangonelPickupPhase.Request);

    private static StandingPoint PickupPoint(RangedSiegeWeapon machine) =>
        ((List<StandingPoint>)AccessTools.Property(typeof(UsableMachine), "AmmoPickUpPoints").GetValue(machine))[0];

    [Fact]
    public void CrewGrant_SeatsPilotAndReloaderWithoutSendingSpareTroopsToThePile()
    {
        var peer = SupplyReplica("crew", trebuchet: true);
        Stop(peer.Info.Agent);
        var weapon = peer.Machine;
        var pilot = New<StandingPoint>();
        var reload = New<StandingPoint>();
        var pickup = PickupPoint(weapon);
        AccessTools.Property(typeof(UsableMachine), "PilotStandingPoint").SetValue(weapon, pilot);
        AccessTools.Field(typeof(RangedSiegeWeapon), "ReloadStandingPoints").SetValue(weapon, new List<StandingPoint> { reload });
        AccessTools.Property(typeof(UsableMachine), "StandingPoints").SetValue(weapon,
            new TaleWorlds.Library.MBList<StandingPoint> { pilot, pickup, reload });
        var troops = new TaleWorlds.MountAndBlade.Missions.AgentList(Enumerable.Range(0, 4).Select(_ => New<Agent>()));
        AccessTools.Field(typeof(Mission), "_activeAgents").SetValue(mission.Instance, troops);
        Mock.Get(Field<INetworkAgentRegistry>(peer.Sut, "agentRegistry"))
            .Setup(r => r.IsLocallyControlled(It.IsAny<Agent>())).Returns(true);
        StubCrewAssignment(nameof(Skip));

        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            var grant = new NetworkSiegeMachineAuthority(weapon.Id.Id, "crew", 3, 3, "host", boulderAmmo: 1);
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "Handle_NetworkMachineAuthority").Invoke(peer.Sut,
                new object[] { new MessagePayload<NetworkSiegeMachineAuthority>(this, grant) });
            GameThread.Run(() => { }, blocking: true);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(weapon.Id.Id));
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "ScanMachineClaims").Invoke(peer.Sut, new object[] { 0.25f });

            Assert.Contains(pilot.MovingAgent, troops);
            Assert.Contains(reload.MovingAgent, troops);
            Assert.NotSame(pilot.MovingAgent, reload.MovingAgent);
            Assert.Null(pickup.MovingAgent);
            Assert.Equal(1, weapon.AmmoCount);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void HostReclaimsTrebuchet_BorrowsOneLoaderBeyondGrantRadiusUntilPilotLeaves(bool alreadyJoined, bool unusedGrantReturned)
    {
        var host = SupplyReplica("host", agentOwner: "host", trebuchet: true);
        var weapon = host.Machine;
        int id = weapon.Id.Id;
        var pilot = New<StandingPoint>();
        var supports = new[] { New<StandingPoint>(), New<StandingPoint>() };
        var pickup = PickupPoint(weapon);
        var team = New<Team>();
        var formation = New<Formation>();
        var soldiers = new[] { New<Agent>(), New<Agent>() };
        AccessTools.Property(typeof(Agent), "Team").SetValue(host.Info.Agent, team);
        var registry = Mock.Get(Field<INetworkAgentRegistry>(host.Sut, "agentRegistry"));
        foreach (var soldier in soldiers)
        {
            AccessTools.Property(typeof(Agent), "Team").SetValue(soldier, team);
            AccessTools.Field(typeof(Agent), "_formation").SetValue(soldier, formation);
            AccessTools.Field(typeof(Agent), "_isDetachableFromFormation").SetValue(soldier, true);
            registry.Setup(r => r.IsLocallyControlled(soldier)).Returns(true);
        }
        AccessTools.Field(typeof(Mission), "_activeAgents").SetValue(mission.Instance,
            new TaleWorlds.MountAndBlade.Missions.AgentList(soldiers));
        AccessTools.Property(typeof(UsableMachine), "PilotStandingPoint").SetValue(weapon, pilot);
        AccessTools.Property(typeof(UsableMachine), "StandingPoints").SetValue(weapon,
            new TaleWorlds.Library.MBList<StandingPoint> { pilot, pickup, supports[0], supports[1] });
        AccessTools.Field(typeof(RangedSiegeWeapon), "CanPickUpAmmoStandingPoints").SetValue(weapon,
            new List<StandingPoint> { pilot, supports[0], supports[1] });
        var formations = new TaleWorlds.Library.MBList<Formation>();
        if (alreadyJoined) formations.Add(formation);
        AccessTools.Field(typeof(UsableMachine), "_userFormations").SetValue(weapon, formations);
        Assert.False(weapon.ForcedUse);
        StubCrewAssignment(nameof(DistantSoldier));
        Stub(typeof(SiegeWeapon), "get_IsDeactivated", nameof(NotAi));
        Stub(typeof(Agent), "get_IsMine", nameof(Active));
        Stub(typeof(UsableMachine), "IsAgentOnInconvenientNavmesh", nameof(NotAi));
        Stub(typeof(Agent), nameof(Agent.TryAttachToFormation), nameof(ReturnToFormation));
        Stub(typeof(Formation), nameof(Formation.JoinDetachment), nameof(JoinWeapon));
        Stub(typeof(Formation), nameof(Formation.LeaveDetachment), nameof(LeaveWeapon));
        Stop(host.Info.Agent);
        Field<Dictionary<int, string>>(host.Sut, "authorityHostControllers")[id] = "host";
        Field<HashSet<int>>(host.Sut, "proximityGrants").Add(id);
        Field<HashSet<int>>(host.Sut, "aiDisabledMachines").Add(id);
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            SiegeMissionAuthorityGate.SetClaimedMachines(new HashSet<int>(), new HashSet<int> { id });
            if (unusedGrantReturned)
            {
                var release = NetworkSiegeMachineClaim.Release(id, "simulator", hostEpoch: 3, authorityRevision: 2);
                AccessTools.Method(typeof(SiegeMachineStateReplicator), "Handle_NetworkMachineClaim").Invoke(host.Sut,
                    new object[] { new MessagePayload<NetworkSiegeMachineClaim>(this, release) });
                GameThread.Run(() => { }, blocking: true);
                Assert.True(Field<Dictionary<int, float>>(host.Sut, "regrantCooldown")[id] > 0f);
            }

            Use(host.Info.Agent, pilot);
            var grants = AccessTools.Method(typeof(SiegeMachineStateReplicator), "EvaluateProximityCrewGrants");
            var assign = AccessTools.Method(typeof(SiegeMachineStateReplicator), "AssignHostLoader");
            var refresh = AccessTools.Method(typeof(SiegeMachineStateReplicator), "RefreshMachineGates");
            Agent loader = null;
            for (int poll = 0; poll < 2; poll++)
            {
                grants.Invoke(host.Sut, new object[] { 0.25f });
                assign.Invoke(host.Sut, null);
                refresh.Invoke(host.Sut, null);

                // Only count our assignment here. Vanilla can send more of the formation afterwards.
                var assigned = Assert.Single(soldiers, soldier => soldier.Detachment == weapon);
                loader ??= assigned;
                Assert.Same(loader, assigned);
                Assert.Same(loader, Assert.Single(supports, point => point.MovingAgent != null).MovingAgent);
                Assert.Same(formation, Assert.Single(weapon.UserFormations));
                Assert.Same(host.Info.Agent, pilot.UserAgent);
                Assert.Null(pickup.MovingAgent);
            }

            Stop(host.Info.Agent);
            refresh.Invoke(host.Sut, null);
            Assert.Null(loader.Detachment);
            if (alreadyJoined) Assert.Same(formation, Assert.Single(weapon.UserFormations));
            else Assert.Empty(weapon.UserFormations);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private static bool JoinWeapon(Formation __instance, IDetachment __0)
    {
        __0.FormationStartUsing(__instance);
        return false;
    }

    private static bool LeaveWeapon(Formation __instance, IDetachment __0)
    {
        __0.FormationStopUsing(__instance);
        return false;
    }

    private void StubCrewAssignment(string position)
    {
        Stub(typeof(UsableMachine), nameof(UsableMachine.IsDisabledForBattleSideAI), nameof(NotAi));
        Stub(typeof(StandingPoint), nameof(StandingPoint.IsDisabledForAgent), nameof(NotAi));
        Stub(typeof(Agent), "get_IsAIControlled", nameof(Active));
        Stub(typeof(Agent), nameof(Agent.CanBeAssignedForScriptedMovement), nameof(Active));
        Stub(typeof(Agent), "get_Position", position);
        Stub(typeof(ScriptComponentBehavior), "get_GameEntity", nameof(Entity));
        Stub(typeof(WeakGameEntity), "get_GlobalPosition", nameof(Skip));
        Stub(typeof(UsableMachine), nameof(UsableMachine.AddAgentAtSlotIndex), nameof(RecordCrewAssignment));
    }

    private static bool DistantSoldier(ref TaleWorlds.Library.Vec3 __result)
    {
        __result = new TaleWorlds.Library.Vec3(60f, 0f, 0f);
        return false;
    }

    private static bool ReturnToFormation(Agent __instance)
    {
        __instance.Detachment = null;
        return false;
    }

    private static bool RecordCrewAssignment(UsableMachine __instance, Agent __0, int __1)
    {
        __instance.StandingPoints[__1].AddMovingAgent(__0);
        AccessTools.Field(typeof(Agent), "_detachment").SetValue(__0, __instance);
        return false;
    }

    [Fact]
    public void LastBoulder_TwoClientsRequestBeforeEitherReply_OnlyOneGrantAndBothPickupsDeactivate()
    {
        var host = SupplyReplica("host");
        var first = SupplyReplica("loader");
        var second = SupplyReplica("other", Guid.NewGuid(), "other");
        var secondInfo = second.Info;
        Mock.Get(Field<INetworkAgentRegistry>(host.Sut, "agentRegistry"))
            .Setup(r => r.TryGetAgentInfo(secondInfo.AgentId, out secondInfo)).Returns(true);
        var one = Serializer.DeepClone(RequestPickup(first.Sut, first.Info, first.Machine));
        var two = Serializer.DeepClone(RequestPickup(second.Sut, second.Info, second.Machine));
        Assert.True(first.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
        Assert.True(second.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
        host.Sut.ApplyMangonelPickup(one);
        host.Sut.ApplyMangonelPickup(two);
        var granted = Serializer.DeepClone(Decision(host.Network, one.RequestId));
        var denied = Serializer.DeepClone(Decision(host.Network, two.RequestId));
        Assert.Equal(MangonelPickupPhase.Granted, granted.Phase);
        Assert.Equal(MangonelPickupPhase.Denied, denied.Phase);
        Assert.Equal(0, host.Machine.AmmoCount);
        Stop(first.Info.Agent);
        Stop(second.Info.Agent);
        first.Sut.ApplyMangonelPickup(granted);
        second.Sut.ApplyMangonelPickup(denied);
        Assert.Same(missile, first.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item);
        Assert.True(second.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
        Assert.All(new[] { host.Machine, first.Machine, second.Machine }, machine =>
        {
            Assert.Equal(0, machine.AmmoCount);
            Assert.True(PickupPoint(machine).IsDeactivated);
        });
        Mock.Get(Field<IMessageBroker>(first.Sut, "messageBroker"))
            .Verify(b => b.Publish(It.IsAny<object>(), It.IsAny<LadderForkGranted>()), Times.Once);
        host.Sut.ApplyMangonelPickup(one);
        first.Sut.ApplyMangonelPickup(granted);
        Assert.Equal(0, host.Machine.AmmoCount);
        Mock.Get(Field<IMessageBroker>(first.Sut, "messageBroker"))
            .Verify(b => b.Publish(It.IsAny<object>(), It.IsAny<LadderForkGranted>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SupplyCatchUp_IsHostOwnedEvenWhenPilotClaimsMachine_AndNeverRefillsFromAnOlderCount(bool trebuchet)
    {
        var host = SupplyReplica("host", trebuchet: trebuchet);
        var joiner = SupplyReplica("loader", trebuchet: trebuchet);
        var capture = AccessTools.Method(typeof(SiegeMachineStateReplicator), "CaptureState");
        var before = (NetworkSiegeMachineState)capture.Invoke(null, new object[] { host.Machine, true, false, null });
        Assert.True(before.HasMangonelAmmo);
        var pilot = (NetworkSiegeMachineState)capture.Invoke(null, new object[] { host.Machine, false, true, null });
        Assert.False(pilot.HasMangonelAmmo);
        host.Sut.ApplyMangonelPickup(new NetworkMangonelAmmoPickup("battle", Guid.NewGuid(), agentId,
            "loader", 7, host.Info.SiegeEquipmentGrantRevision, 1496, 1400, "host", 3));
        var after = Serializer.DeepClone((NetworkSiegeMachineState)capture.Invoke(null, new object[] { host.Machine, true, false, null }));
        Assert.True(after.HasMangonelAmmo);
        Assert.Equal(0, after.MangonelAmmo);
        var apply = AccessTools.Method(typeof(SiegeMachineStateReplicator), "Apply");
        apply.Invoke(null, new object[] { joiner.Machine, after });
        apply.Invoke(null, new object[] { joiner.Machine, before });
        Assert.Equal(0, joiner.Machine.AmmoCount);
        Assert.True(PickupPoint(joiner.Machine).IsDeactivated);
    }

    [Theory]
    [InlineData("other-battle", "host", 3, "loader", 7)]
    [InlineData("battle", "old-host", 3, "loader", 7)]
    [InlineData("battle", "host", 2, "loader", 7)]
    [InlineData("battle", "host", 3, "other", 7)]
    [InlineData("battle", "host", 3, "loader", 6)]
    public void StalePickup_DoesNotConsumeSupply(string battle, string hostId, int epoch, string owner, long revision)
    {
        var host = SupplyReplica("host");
        host.Sut.ApplyMangonelPickup(new NetworkMangonelAmmoPickup(battle, Guid.NewGuid(), agentId,
            owner, revision, host.Info.SiegeEquipmentGrantRevision, 1496, 1400, hostId, epoch));
        Assert.Equal(1, host.Machine.AmmoCount);
        Assert.Empty(host.Network.Invocations);
    }

    [Fact]
    public void LateRegistration_RetainsPickupUntilAgentIsKnown_ThenConsumesOnce()
    {
        var host = SupplyReplica("host");
        var info = host.Info;
        var registry = Mock.Get(Field<INetworkAgentRegistry>(host.Sut, "agentRegistry"));
        bool registered = false;
        registry.Setup(r => r.TryGetAgentInfo(agentId, out info)).Returns(() => registered);
        var request = new NetworkMangonelAmmoPickup("battle", Guid.NewGuid(), agentId,
            "loader", 7, info.SiegeEquipmentGrantRevision, 1496, 1400, "host", 3);
        host.Sut.ApplyMangonelPickup(request);
        Assert.Equal(1, host.Machine.AmmoCount);
        registered = true;
        AccessTools.Method(typeof(SiegeMachineStateReplicator), "TickMangonelPickups").Invoke(host.Sut, null);
        Assert.Equal(0, host.Machine.AmmoCount);
        Assert.Equal(MangonelPickupPhase.Granted, Decision(host.Network, request.RequestId).Phase);
        Assert.Empty(Field<Dictionary<Guid, NetworkMangonelAmmoPickup>>(host.Sut, "pendingMangonelPickups"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateApproval_DoesNotOverwriteANewerGrantOrAnAgentAuthorityChange(bool newerGrant)
    {
        var picker = SupplyReplica("loader");
        var request = RequestPickup(picker.Sut, picker.Info, picker.Machine);
        if (newerGrant) picker.Info.RecordSiegeGrant(Guid.NewGuid(), request.GrantRevision + 1);
        else AccessTools.Property(typeof(CoopAgentInfo), nameof(CoopAgentInfo.AuthorityRevision)).SetValue(picker.Info, 8L);
        picker.Sut.ApplyMangonelPickup(request.Decide(true, 0));
        Assert.True(picker.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
        Assert.Equal(0, picker.Machine.AmmoCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastBoulderApprovedAfterAiReturnsToPile_LoaderHeadsToLoadPoint(bool trebuchet)
    {
        var loader = SupplyReplica("loader", trebuchet: trebuchet);
        var agent = loader.Info.Agent;
        var machine = loader.Machine;
        var request = RequestPickup(loader.Sut, loader.Info, machine);
        Stop(agent);
        Use(agent, PickupPoint(machine));
        SetState(machine, RangedSiegeWeapon.WeaponState.LoadingAmmo);
        SetUpAiLoader(machine, agent);

        loader.Sut.ApplyMangonelPickup(request.Decide(true, 0));

        Assert.True(PickupPoint(machine).IsDeactivated);
        Assert.Null(agent.CurrentlyUsedGameObject);
        Assert.Same(missile, agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item);
        Assert.DoesNotContain(Agent.StopUsingGameObjectFlags.AutoAttachAfterStoppingUsingGameObject, StopFlags);
        Assert.Same(Field<StandingPoint>(machine, "LoadAmmoStandingPoint"), agent.HumanAIComponent.GetCurrentlyMovingGameObject());
    }

    private void SetUpAiLoader(RangedSiegeWeapon machine, Agent agent)
    {
        AccessTools.Field(typeof(RangedSiegeWeapon), "ReloaderAgent").SetValue(machine, agent);
        AccessTools.Field(typeof(Agent), "_detachment").SetValue(agent, machine);
        AccessTools.Property(typeof(Agent), "HumanAIComponent").SetValue(agent, New<HumanAIComponent>());
        AccessTools.Field(typeof(UsableMachine), "_ai").SetValue(machine, machine is Trebuchet ? New<TrebuchetAI>() : New<MangonelAI>());
        harmony.Patch(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.IsAIControlled)),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(Active)));
        Stub(typeof(HumanAIComponent), nameof(HumanAIComponent.MoveToUsableGameObject), nameof(RecordDestination));
    }

    private static bool RecordDestination(HumanAIComponent __instance, UsableMissionObject __0)
    {
        AccessTools.Field(typeof(HumanAIComponent), "_objectOfInterest").SetValue(__instance, __0);
        return false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FireTrebuchetPickup_ReplacesOnlyTheBoulderHeldWhenRequested(bool droppedBeforeReply)
    {
        var host = SupplyReplica("host", trebuchet: true);
        var loader = SupplyReplica("loader", trebuchet: true);
        var pot = new ItemObject("pot");
        pot.AddWeapon(new WeaponComponentData(null, WeaponClass.Boulder, default), null);
        foreach (var replica in new[] { host, loader })
        {
            AccessTools.Field(typeof(RangedSiegeWeapon), "OriginalMissileItem").SetValue(replica.Machine, pot);
            replica.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot] = new MissionWeapon(missile, null, null, 1);
        }

        var request = Serializer.DeepClone(RequestPickup(loader.Sut, loader.Info, loader.Machine));
        Stop(loader.Info.Agent);
        host.Sut.ApplyMangonelPickup(request);
        var grant = Serializer.DeepClone(Decision(host.Network, request.RequestId));
        Assert.Equal(MangonelPickupPhase.Granted, grant.Phase);
        if (droppedBeforeReply) Remove(loader.Info.Agent, EquipmentIndex.ExtraWeaponSlot);
        loader.Sut.ApplyMangonelPickup(grant);

        Assert.Same(droppedBeforeReply ? null : pot, loader.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item);
        Assert.Equal(0, host.Machine.AmmoCount);
        Assert.Equal(0, loader.Machine.AmmoCount);
    }

    private static bool LoadProgress(ref float __result)
    {
        __result = 0.6f;
        return false;
    }

    [Fact]
    public void TrebuchetLoaderUsesFirePot_HostCanGrantTheNextBoulder()
    {
        var host = SupplyReplica("host", trebuchet: true);
        var loader = SupplyReplica("loader", trebuchet: true);
        var pot = new ItemObject("pot");
        pot.AddWeapon(new WeaponComponentData(null, WeaponClass.Boulder, default), null);
        var machine = (Trebuchet)loader.Machine;
        var agent = loader.Info.Agent;
        var point = Field<StandingPointWithWeaponRequirement>(machine, "LoadAmmoStandingPoint");
        Stop(agent);
        Use(agent, point);
        agent.Equipment[EquipmentIndex.ExtraWeaponSlot] = new MissionWeapon(pot, null, null, 1);
        host.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot] = new MissionWeapon(pot, null, null, 1);
        SetState(machine, RangedSiegeWeapon.WeaponState.LoadingAmmo);
        CurrentActions[agent] = ActionIndexCache.act_usage_trebuchet_load_ammo;
        AccessTools.Field(typeof(Trebuchet), "_ammoLoadPoints").SetValue(machine,
            new List<StandingPointWithWeaponRequirement> { point });
        AccessTools.Field(typeof(Trebuchet), "_sling").SetValue(machine, New<SynchedMissionObject>());
        AccessTools.Property(typeof(RangedSiegeWeapon), "Projectile").SetValue(machine, New<SynchedMissionObject>());
        Stub(typeof(RangedSiegeWeapon), "OnTick", nameof(BaseTick));
        Stub(typeof(WeakGameEntity), "IsVisibleIncludeParents", nameof(Active));
        Stub(typeof(Agent), nameof(Agent.GetCurrentActionProgress), nameof(LoadProgress));
        Stub(typeof(RangedSiegeWeapon), "ChangeProjectileEntityServer", nameof(Skip));
        Stub(typeof(SynchedMissionObject), "SetVisibleSynched", nameof(Skip));
        harmony.Patch(AccessTools.Method(typeof(SynchedMissionObject), nameof(SynchedMissionObject.SetAnimationAtChannelSynched),
            new[] { typeof(string), typeof(int), typeof(float) }),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(Skip)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(ScriptComponentBehavior), "GameEntity"),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(Entity)));
        harmony.Patch(AccessTools.PropertySetter(typeof(RangedSiegeWeapon), nameof(RangedSiegeWeapon.State)),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(NativeState)));
        harmony.CreateClassProcessor(typeof(MangonelAmmoPickupPatch)).Patch();

        bool oldEnabled = BattleSpawnConfig.Enabled;
        Action<MessagePayload<MangonelAmmoConsumed>> receive = payload =>
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "HandleMangonelAmmoConsumed").Invoke(loader.Sut,
                new object[] { payload });
        MessageBroker.Instance.Subscribe(receive);
        BattleSpawnConfig.Enabled = true;
        BattleSpawnGate.BeginBattle("trebuchet-fire-pot");
        try
        {
            AccessTools.DeclaredMethod(typeof(Trebuchet), "OnTick").Invoke(machine, new object[] { 0.1f });
            Assert.Equal(RangedSiegeWeapon.WeaponState.WaitingBeforeIdle, machine.State);
            Assert.True(agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
            host.Sut.ApplyMangonelLoad(Serializer.DeepClone(Sent(loader.Network, MangonelLoadPhase.OwnerConsumed)));
            Assert.True(host.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
        }
        finally
        {
            MessageBroker.Instance.Unsubscribe(receive);
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = oldEnabled;
        }

        Stop(agent);
        Use(agent, PickupPoint(machine));
        var next = RequestPickup(loader.Sut, loader.Info, machine);
        host.Sut.ApplyMangonelPickup(next);
        Assert.Equal(MangonelPickupPhase.Granted, Decision(host.Network, next.RequestId).Phase);
        Assert.Equal(0, host.Machine.AmmoCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PromotionBeforeLoaderRegistration_AnnouncesExhaustedSupply(bool trebuchet)
    {
        var peer = SupplyReplica("pilot", Guid.NewGuid(), trebuchet: trebuchet);
        var request = new NetworkMangonelAmmoPickup("battle", Guid.NewGuid(), agentId,
            "loader", 7, 0, peer.Machine.Id.Id, 1400, "host", 3);
        peer.Sut.ApplyMangonelPickup(Serializer.DeepClone(request.Decide(true, 0)));

        var session = Mock.Get(Field<IBattleSession>(peer.Sut, "session"));
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        session.SetupGet(s => s.HostControllerId).Returns("pilot");
        session.SetupGet(s => s.HostEpoch).Returns(4);
        AccessTools.Method(typeof(SiegeMachineStateReplicator), "ReannounceAuthorityAfterPromotion").Invoke(peer.Sut, null);
        var grant = Assert.Single(peer.Network.Invocations.SelectMany(i => i.Arguments).OfType<NetworkSiegeMachineAuthority>());
        Assert.Equal(0, grant.BoulderAmmo);
        Assert.True(PickupPoint(peer.Machine).IsDeactivated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PilotPromotedBeforeSnapshot_GrantPreservesEmptySupplyWhenBufferedPickupExpires(bool trebuchet)
    {
        var host = SupplyReplica("host", trebuchet: trebuchet);
        var peer = SupplyReplica("pilot", Guid.NewGuid(), trebuchet: trebuchet);
        int id = host.Machine.Id.Id;
        var request = new NetworkMangonelAmmoPickup("battle", Guid.NewGuid(), agentId,
            "loader", 7, host.Info.SiegeEquipmentGrantRevision, id, 1400, "host", 3);
        host.Sut.ApplyMangonelPickup(request);
        var machines = Field<Dictionary<int, UsableMachine>>(peer.Sut, "machinesById");
        machines.Remove(id);
        peer.Sut.ApplyMangonelPickup(Serializer.DeepClone(Decision(host.Network, request.RequestId)));
        Assert.Single(Field<Dictionary<Guid, NetworkMangonelAmmoPickup>>(peer.Sut, "pendingMangonelPickups"));
        machines[id] = peer.Machine;
        Assert.Equal(1, peer.Machine.AmmoCount);

        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            SiegeMissionAuthorityGate.SetClaimedMachines(new HashSet<int>(), new HashSet<int> { id });
            Field<Dictionary<int, string>>(host.Sut, "authorityHostControllers")[id] = "host";
            Field<HashSet<int>>(host.Sut, "proximityGrants").Add(id);
            Field<HashSet<int>>(host.Sut, "aiDisabledMachines").Add(id);
            var claim = new NetworkSiegeMachineClaim(id, "pilot");
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "Handle_NetworkMachineClaim").Invoke(host.Sut,
                new object[] { new MessagePayload<NetworkSiegeMachineClaim>(this, claim) });
            GameThread.Run(() => { }, blocking: true);
            var grant = Serializer.DeepClone(Assert.Single(host.Network.Invocations.SelectMany(i => i.Arguments)
                .OfType<NetworkSiegeMachineAuthority>()));

            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            int? ammoAtGrant = null;
            peer.Sut.AuthorityChanged += _ => ammoAtGrant = peer.Machine.AmmoCount;
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "Handle_NetworkMachineAuthority").Invoke(peer.Sut,
                new object[] { new MessagePayload<NetworkSiegeMachineAuthority>(this, grant) });
            GameThread.Run(() => { }, blocking: true);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
            Assert.Equal(0, ammoAtGrant);
            Assert.True(PickupPoint(peer.Machine).IsDeactivated);

            // The host leaves after granting the pilot but before sending the new snapshot.
            var session = Mock.Get(Field<IBattleSession>(peer.Sut, "session"));
            session.SetupGet(s => s.IsLocalHost).Returns(true);
            session.SetupGet(s => s.HostControllerId).Returns("pilot");
            session.SetupGet(s => s.HostEpoch).Returns(4);
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "ReannounceAuthorityAfterPromotion").Invoke(peer.Sut, null);
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "TickMangonelPickups").Invoke(peer.Sut, null);
            Assert.Empty(Field<Dictionary<Guid, NetworkMangonelAmmoPickup>>(peer.Sut, "pendingMangonelPickups"));
            var promoted = Assert.Single(peer.Network.Invocations.SelectMany(i => i.Arguments).OfType<NetworkSiegeMachineAuthority>());
            Assert.Equal(0, promoted.BoulderAmmo);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void NativeFinitePickup_InstalledPatchReservesOnHostAndConsumesExactlyOnce(bool localHost, bool trebuchet)
    {
        string owner = localHost ? "host" : "loader";
        var picker = SupplyReplica(owner, agentOwner: owner, trebuchet: trebuchet);
        SetState(picker.Machine, RangedSiegeWeapon.WeaponState.Idle);
        CurrentActions[picker.Info.Agent] = ActionIndexCache.act_pickup_boulder_end;
        Stub(typeof(RangedSiegeWeapon), "OnTick", nameof(BaseTick));
        Stub(typeof(WeakGameEntity), "IsVisibleIncludeParents", nameof(Active));
        harmony.Patch(AccessTools.PropertyGetter(typeof(ScriptComponentBehavior), "GameEntity"),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(Entity)));
        if (localHost) SetUpAiLoader(picker.Machine, picker.Info.Agent);
        else harmony.Patch(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.IsAIControlled)),
            prefix: new HarmonyMethod(typeof(MangonelLoadReplicationTests), nameof(NotAi)));
        var category = typeof(MangonelAmmoPickupPatch).GetCustomAttributes(typeof(HarmonyPatchCategory), false)
            .Cast<HarmonyPatchCategory>().Single();
        Assert.Equal(MissionModule.WeaponPickupPatchCategory, category.info.category);
        harmony.CreateClassProcessor(typeof(MangonelAmmoPickupPatch)).Patch();
        var repeatedHarmony = new Harmony(harmony.Id + ".repeated");
        repeatedHarmony.CreateClassProcessor(typeof(MangonelAmmoPickupPatch)).Patch();
        Assert.Contains(Harmony.GetPatchInfo(AccessTools.DeclaredMethod(picker.Machine.GetType(), "OnTick")).Transpilers,
            p => p.PatchMethod.DeclaringType == typeof(MangonelAmmoPickupPatch));
        bool oldEnabled = BattleSpawnConfig.Enabled;
        Action<MessagePayload<MangonelAmmoPickup>> receive = payload =>
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "HandleMangonelAmmoPickup").Invoke(picker.Sut,
                new object[] { payload });
        MessageBroker.Instance.Subscribe(receive);
        BattleSpawnConfig.Enabled = true;
        BattleSpawnGate.BeginBattle("finite-mangonel-pickup");
        try
        {
            AccessTools.DeclaredMethod(picker.Machine.GetType(), "OnTick").Invoke(picker.Machine, new object[] { 0.1f });
            Assert.Equal(!localHost, picker.Info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty);
            Assert.Null(picker.Info.Agent.CurrentlyUsedGameObject);
            Assert.Equal(Agent.StopUsingGameObjectFlags.None, Assert.Single(StopFlags));
            if (localHost)
                Assert.Same(Field<StandingPoint>(picker.Machine, "LoadAmmoStandingPoint"),
                    picker.Info.Agent.HumanAIComponent.GetCurrentlyMovingGameObject());
            Assert.Equal(localHost ? 0 : 1, picker.Machine.AmmoCount);
            Assert.Single(picker.Network.Invocations.SelectMany(i => i.Arguments).OfType<NetworkMangonelAmmoPickup>());
        }
        finally
        {
            repeatedHarmony.UnpatchAll(repeatedHarmony.Id);
            MessageBroker.Instance.Unsubscribe(receive);
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = oldEnabled;
        }
    }
}
