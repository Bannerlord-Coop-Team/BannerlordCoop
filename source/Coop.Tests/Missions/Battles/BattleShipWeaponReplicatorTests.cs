using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Surrogates;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using Newtonsoft.Json.Linq;
using ProtoBuf;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

[Collection("Mission.Current")]
public class BattleShipWeaponReplicatorTests
{
    private const string Own = "local";
    private const string Peer = "peer";
    private const string Instance = "MapEvent_1";
    private const string WeaponKey = "3:ballista_holder/0:ship_ballista";
    private const int HostEpoch = 3;
    private static readonly string[] InMission = { Peer, "someone_else" };

    // M12: only the hull's owner simulates its weapon, so a copy's local AI never aims, loads or fires it.
    [Fact]
    public void Tick_SimulatesOnlyTheWeaponsOfHullsThisClientOwns()
    {
        var harness = new Harness();
        var own = harness.Register(Own, isNpcParty: false);
        harness.Register(Peer, isNpcParty: false);
        var swapping = harness.Register(Own, isNpcParty: true);
        harness.HullAuthority.Setup(a => a.IsReplacing(swapping.Ship.ShipId)).Returns(true);
        IReadOnlyCollection<MissionObject> simulated = null;
        harness.Engine.Setup(e => e.SetSimulatedWeapons(It.IsAny<IReadOnlyCollection<MissionObject>>()))
            .Callback<IReadOnlyCollection<MissionObject>>(weapons => simulated = weapons);

        harness.Replicator.Tick(0.01f);
        harness.Replicator.Tick(0.01f);

        Assert.Equal(new MissionObject[] { own.Weapon }, simulated);
        harness.Engine.Verify(e => e.SetSimulatedWeapons(It.IsAny<IReadOnlyCollection<MissionObject>>()), Times.Once);
    }

    [Fact]
    public void Tick_HandsAnAiHullsWeaponToItsNewHost()
    {
        var harness = new Harness();
        var ai = harness.Register(Peer, isNpcParty: true);
        IReadOnlyCollection<MissionObject> simulated = null;
        harness.Engine.Setup(e => e.SetSimulatedWeapons(It.IsAny<IReadOnlyCollection<MissionObject>>()))
            .Callback<IReadOnlyCollection<MissionObject>>(weapons => simulated = weapons);
        harness.Replicator.Tick(0.01f);
        bool simulatedBefore = simulated.Contains(ai.Weapon);

        ai.Ship.CurrentAuthority = Own;
        harness.Replicator.Tick(0.01f);

        Assert.False(simulatedBefore);
        Assert.Equal(new MissionObject[] { ai.Weapon }, simulated);
    }

    [Fact]
    public void Tick_SendsAnOwnWeaponsState_OnlyWhenItChanges()
    {
        var harness = new Harness();
        var own = harness.Register(Own, isNpcParty: false);
        harness.Register(Peer, isNpcParty: false);
        harness.Engine.SetupSequence(e => e.ReadWeaponState(own.Weapon))
            .Returns(new BattleShipWeaponState(0.2f, 0.1f, 0, 5))
            .Returns(new BattleShipWeaponState(0.2f, 0.1f, 0, 5))
            .Returns(new BattleShipWeaponState(0.2f, 0.1f, 7, 4));

        for (int tick = 0; tick < 3; tick++)
            harness.Replicator.Tick(BattleShipWeaponReplicator.SendIntervalSeconds);

        var sent = harness.Sent<NetworkShipWeaponState>();
        Assert.Equal(new long[] { 1, 2 }, sent.Select(state => state.Revision));
        Assert.All(sent, state => Assert.Equal(own.Ship.ShipId, state.ShipId));
        Assert.All(sent, state => Assert.Equal(WeaponKey, state.WeaponKey));
        Assert.Equal(7, sent[1].State.WeaponState);
        harness.Engine.Verify(e => e.ReadWeaponState(It.Is<MissionObject>(weapon => weapon != own.Weapon)), Times.Never);
    }

    [Fact]
    public void Tick_CoalescesSpentPhases_ButSendsKeyframesAimAndReload()
    {
        var harness = new Harness();
        var own = harness.Register(Own, isNpcParty: false);
        var shooting = new BattleShipWeaponState(0.2f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Shooting, 5);
        var waiting = new BattleShipWeaponState(0.2f, 0.1f, (int)RangedSiegeWeapon.WeaponState.WaitingAfterShooting, 5);
        var beforeReloading = new BattleShipWeaponState(0.2f, 0.1f, (int)RangedSiegeWeapon.WeaponState.WaitingBeforeReloading, 5);
        var adjustedAim = new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.WaitingBeforeReloading, 5);
        var reloading = new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Reloading, 5);
        var loaded = new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Idle, 4);

        const float sendInterval = BattleShipWeaponReplicator.SendIntervalSeconds;
        var samples = new (BattleShipWeaponState State, float Elapsed, int SentCount)[]
        {
            (shooting, sendInterval, 1),
            (waiting, sendInterval, 1),
            (waiting, BattleShipWeaponReplicator.KeyframeSeconds, 2),
            (beforeReloading, sendInterval, 2),
            (adjustedAim, sendInterval, 3),
            (reloading, sendInterval, 4),
            (loaded, sendInterval, 5),
        };
        BattleShipWeaponState sampled = null;
        harness.Engine.Setup(e => e.ReadWeaponState(own.Weapon)).Returns(() => sampled);
        foreach (var (state, elapsed, sentCount) in samples)
        {
            sampled = state;
            harness.Replicator.Tick(elapsed);
            Assert.Equal(sentCount, harness.Sent<NetworkShipWeaponState>().Count);
        }

        var sent = harness.Sent<NetworkShipWeaponState>();
        Assert.Equal(new[] { shooting, waiting, adjustedAim, reloading, loaded }.Select(WireFields),
            sent.Select(message => WireFields(message.State)));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, sent.Select(message => message.Revision));

        static (int Phase, float Direction, float ReleaseAngle, int Ammo) WireFields(BattleShipWeaponState state) =>
            (state.WeaponState, state.Direction, state.ReleaseAngle, state.AmmoCount);
    }

    // S18 A2: a received shot and the reload state it caused wait for the naval tick, then apply in that order, so the state's
    // reload animation never plays before the shot's fire animation.
    [Fact]
    public void ReceivedShotAndState_WaitForTheTick_ThenApplyInArrivalOrder()
    {
        using var mission = new MissionCurrentScope();
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        var applied = new List<string>();
        harness.Engine.Setup(e => e.ReplayWeaponShot(copy.Weapon, It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(), It.IsAny<bool>()))
            .Callback(() => applied.Add("shot"))
            .Returns(true);
        harness.Engine.Setup(e => e.ApplyWeaponState(copy.Weapon, It.IsAny<BattleShipWeaponState>(), It.IsAny<BattleShipWeaponState>()))
            .Callback<MissionObject, BattleShipWeaponState, BattleShipWeaponState>((_, state, _) => applied.Add($"state {state.WeaponState}"));
        harness.Replicator.Tick(0.01f);

        harness.Broker.Publish(this, Shot(copy.Ship.ShipId, Peer));
        harness.Broker.Publish(this, new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0,
            new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Reloading, 3)));
        GameThread.Run(() => { }, blocking: true);
        Assert.Empty(applied);
        harness.Arrivals.ApplyAll();

        Assert.Equal(new[] { "shot", "state 7" }, applied);
    }

    // S18 A3: an unchanged state goes out again each keyframe, so a peer that dropped one around a host change catches up.
    [Fact]
    public void Tick_ResendsAnUnchangedOwnState_EachKeyframe()
    {
        var harness = new Harness();
        var own = harness.Register(Own, isNpcParty: false);
        harness.Engine.Setup(e => e.ReadWeaponState(own.Weapon)).Returns(new BattleShipWeaponState(0.2f, 0.1f, 0, 5));

        for (int tick = 0; tick < 12; tick++)
            harness.Replicator.Tick(BattleShipWeaponReplicator.SendIntervalSeconds);

        Assert.Equal(new long[] { 1, 2 }, harness.Sent<NetworkShipWeaponState>().Select(state => state.Revision));
    }

    // S18 D1: a copy caught mid-reload and taken over in place (a capture's adopt) starts loaded with the reload's bolt spent,
    // as a swap carries it, instead of loaded with every bolt; the carry applies before this client claims the weapon.
    [Fact]
    public void Tick_TakingOverACopyMidReloadInPlace_CarriesItLoadedWithOneBoltFewer()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        var reloading = new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Reloading, 3);
        var calls = new List<string>();
        harness.Engine.Setup(e => e.ApplyWeaponState(copy.Weapon, It.IsAny<BattleShipWeaponState>(), It.IsAny<BattleShipWeaponState>()))
            .Callback<MissionObject, BattleShipWeaponState, BattleShipWeaponState>((_, state, _) =>
                calls.Add($"apply {state.WeaponState}/{state.AmmoCount}"));
        harness.Engine.Setup(e => e.SetSimulatedWeapons(It.IsAny<IReadOnlyCollection<MissionObject>>()))
            .Callback<IReadOnlyCollection<MissionObject>>(weapons => calls.Add($"simulate {weapons.Count}"));
        harness.Replicator.Tick(0.01f);
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0, reloading));

        copy.Ship.CurrentAuthority = Own;
        harness.Replicator.Tick(0.01f);

        Assert.Equal(new[] { "simulate 0", "apply 7/3", "apply 0/2", "simulate 1" }, calls);
    }

    [Theory]
    [InlineData((int)RangedSiegeWeapon.WeaponState.Reloading, 3, 2)]
    [InlineData((int)RangedSiegeWeapon.WeaponState.WaitingAfterShooting, 1, 0)]
    // No bolt left to spend: the count stays at 0 rather than going negative.
    [InlineData((int)RangedSiegeWeapon.WeaponState.Reloading, 0, 0)]
    public void CarriedState_IsLoadedWithTheReloadsBoltSpent(int weaponState, int ammo, int expectedAmmo)
    {
        var carried = BattleShipWeaponReplicator.CarriedState(new BattleShipWeaponState(0.3f, 0.1f, weaponState, ammo));

        Assert.Equal((int)RangedSiegeWeapon.WeaponState.Idle, carried.WeaponState);
        Assert.Equal(expectedAmmo, carried.AmmoCount);
        Assert.Equal(0.3f, carried.Direction);
    }

    [Fact]
    public void CarriedState_KeepsALoadedWeaponOrNone()
    {
        Assert.Null(BattleShipWeaponReplicator.CarriedState(new BattleShipWeaponState(0.3f, 0.1f, 0, 3)));
        Assert.Null(BattleShipWeaponReplicator.CarriedState(null));
    }

    [Fact]
    public void LocalFire_OfAnOwnWeapon_SendsTheShotByShipAndWeaponKey()
    {
        var harness = new Harness();
        var own = harness.Register(Own, isNpcParty: false);
        var gunner = CreateAgent();
        var gunnerId = Guid.NewGuid();
        var gunnerInfo = new CoopAgentInfo(Own, Own, Instance, gunner, gunnerId, 1);
        harness.Agents.Setup(a => a.TryGetAgentInfo(gunner, out gunnerInfo)).Returns(true);
        harness.Replicator.Tick(0.01f);

        harness.Fire(own.Weapon, gunner);

        var shot = Assert.Single(harness.Sent<NetworkShipWeaponShot>());
        Assert.Equal(own.Ship.ShipId, shot.ShipId);
        Assert.Equal(WeaponKey, shot.WeaponKey);
        Assert.Equal(Own, shot.OwnerControllerId);
        Assert.Equal(HostEpoch, shot.HostEpoch);
        Assert.Equal(gunnerId, shot.ShooterAgentId);
        Assert.Equal("ballista_projectile", shot.MissileItemId);
    }

    [Fact]
    public void LocalFire_OfACopysWeapon_SendsNothing()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        harness.Replicator.Tick(0.01f);

        harness.Fire(copy.Weapon, null);

        Assert.Empty(harness.Sent<NetworkShipWeaponShot>());
    }

    // M12 r1: who simulates a weapon changes only in Tick, together with the simulation claim, so a stream never disagrees with it.
    [Fact]
    public void LocalFire_OfAWeaponNotClaimedYet_SendsNothing_UntilTheNextTickClaimsIt()
    {
        var harness = new Harness();
        var own = harness.Register(Own, isNpcParty: false);

        harness.Fire(own.Weapon, null);
        int beforeTick = harness.Sent<NetworkShipWeaponShot>().Count;
        harness.Replicator.Tick(0.01f);
        harness.Fire(own.Weapon, null);

        Assert.Equal(0, beforeTick);
        Assert.Single(harness.Sent<NetworkShipWeaponShot>());
        harness.Engine.Verify(e => e.TryGetWeapon(It.IsAny<MissionObject>(), out It.Ref<MissionObject>.IsAny, out It.Ref<string>.IsAny),
            Times.Once);
    }

    [Theory]
    [InlineData(Peer, Peer, true, null)]
    [InlineData(Peer, "someone_else", true, "not_authority")]
    [InlineData(Own, Own, true, "own_hull")]
    [InlineData(Peer, Peer, false, "invalid_shot")]
    public void ValidateShot_AcceptsOnlyAValidShotFromTheHullAuthority(string authority, string sender, bool valid, string expected)
    {
        var ship = new NetworkShipInfo(Guid.NewGuid(), authority, null, false, ShipTestHulls.Create(), null);

        Assert.Equal(expected, BattleShipWeaponReplicator.ValidateShot(ship, Own, Shot(ship.ShipId, sender, missileItemId: valid ? "ballista_projectile" : null), InMission));
    }

    // M12 no double damage: the replayed bolt is the shooter's puppet's, never an agent this client drives, so the agent blow
    // and hull damage gates drop its hits; the real hit reaches the hull's owner from the shooter's owner.
    [Fact]
    public void AcceptShot_ReplaysWithTheShootersPuppet_NeverAnAgentThisClientDrives()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        var puppet = CreateAgent();
        var puppetId = Guid.NewGuid();
        var puppetInfo = new CoopAgentInfo(Peer, Peer, Instance, puppet, puppetId, 1);
        harness.Agents.Setup(a => a.TryGetAgentInfo(puppetId, out puppetInfo)).Returns(true);
        var driven = CreateAgent();
        var drivenId = Guid.NewGuid();
        var drivenInfo = new CoopAgentInfo(Own, Own, Instance, driven, drivenId, 1);
        harness.Agents.Setup(a => a.TryGetAgentInfo(drivenId, out drivenInfo)).Returns(true);
        harness.Agents.Setup(a => a.IsLocallyControlled(drivenId)).Returns(true);
        var shooters = new List<Agent>();
        harness.Engine.Setup(e => e.ReplayWeaponShot(copy.Weapon, It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(), It.IsAny<bool>()))
            .Callback<MissionObject, NetworkShipWeaponShot, Agent, bool>((_, _, shooter, _) => shooters.Add(shooter))
            .Returns(true);
        harness.Replicator.Tick(0.01f);

        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer, shooterAgentId: puppetId));
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer, shooterAgentId: drivenId));
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer, shooterAgentId: Guid.NewGuid()));

        Assert.Equal(new[] { puppet, null, null }, shooters);
        harness.Network.Verify(n => n.SendAll(It.IsAny<IMessage>()), Times.Never);
    }

    [Fact]
    public void AcceptShot_DropsAShotForAnUnknownHullOrWeapon_OrFromASupersededHost()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        var ai = harness.Register(Peer, isNpcParty: true);
        harness.Replicator.Tick(0.01f);

        harness.Replicator.AcceptShot(Shot(Guid.NewGuid(), Peer));
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer, weaponKey: "1:other_weapon"));
        harness.Replicator.AcceptShot(Shot(ai.Ship.ShipId, Peer, hostEpoch: HostEpoch - 1));

        harness.Engine.Verify(e => e.ReplayWeaponShot(It.IsAny<MissionObject>(), It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(),
            It.IsAny<bool>()), Times.Never);
        Assert.Equal(3, (long)harness.Inspect()["shotsDropped"]!);
        Assert.Equal("shot_stale_epoch", (string)harness.Inspect()["lastDrop"]!);
    }

    [Fact]
    public void AcceptShot_PlaysTheLaunchEffectsOncePerVolley()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        var effects = new List<bool>();
        harness.Engine.Setup(e => e.ReplayWeaponShot(copy.Weapon, It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(), It.IsAny<bool>()))
            .Callback<MissionObject, NetworkShipWeaponShot, Agent, bool>((_, _, _, launch) => effects.Add(launch))
            .Returns(true);
        harness.Replicator.Tick(0.01f);

        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.Tick(BattleShipWeaponReplicator.VolleySeconds + 0.1f);
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));

        Assert.Equal(new[] { true, false, true }, effects);
    }

    [Theory]
    [InlineData(Peer, Peer, false, 5, 4, 0, 0, null)]
    [InlineData(Peer, "someone_else", false, 5, 4, 0, 0, "not_authority")]
    [InlineData(Own, Own, false, 5, 4, 0, 0, "own_hull")]
    [InlineData(Peer, Peer, false, 4, 4, 0, 0, "stale")]
    [InlineData(Peer, Peer, true, 1, 9, 4, 3, null)]
    [InlineData(Peer, Peer, true, 9, 1, 2, 3, "stale_epoch")]
    public void ValidateState_AcceptsOnlyTheAuthoritysNewerState(string authority, string sender, bool isNpcParty, long revision,
        long appliedRevision, int epoch, int appliedEpoch, string expected)
    {
        var ship = new NetworkShipInfo(Guid.NewGuid(), authority, null, isNpcParty, ShipTestHulls.Create(), null);
        var state = new NetworkShipWeaponState(ship.ShipId, WeaponKey, sender, revision, epoch, new BattleShipWeaponState(0f, 0f, 0, 3));

        Assert.Equal(expected, BattleShipWeaponReplicator.ValidateState(ship, Own, state, appliedRevision, appliedEpoch, InMission));
    }

    [Fact]
    public void ValidateState_RejectsAnInvalidState()
    {
        var ship = new NetworkShipInfo(Guid.NewGuid(), Peer, null, false, ShipTestHulls.Create(), null);
        var state = new NetworkShipWeaponState(ship.ShipId, WeaponKey, Peer, 1, 0, new BattleShipWeaponState(float.NaN, 0f, 0, 3));

        Assert.Equal("invalid_state", BattleShipWeaponReplicator.ValidateState(ship, Own, state, 0, 0, InMission));
    }

    [Fact]
    public void AcceptState_ForAHullNotSpawnedYet_AppliesOnceItRegisters_AndHandsOverThePreviousState()
    {
        var harness = new Harness();
        var shipId = Guid.NewGuid();
        var loaded = new BattleShipWeaponState(0.3f, 0.1f, 0, 5);
        var reloading = new BattleShipWeaponState(0.3f, 0.1f, 7, 4);
        harness.Replicator.AcceptState(new NetworkShipWeaponState(shipId, WeaponKey, Peer, 1, 0, loaded));
        harness.Engine.Verify(e => e.ApplyWeaponState(It.IsAny<MissionObject>(), It.IsAny<BattleShipWeaponState>(),
            It.IsAny<BattleShipWeaponState>()), Times.Never);

        var copy = harness.Register(Peer, isNpcParty: false, shipId);
        harness.Replicator.Tick(0.01f);
        harness.Replicator.AcceptState(new NetworkShipWeaponState(shipId, WeaponKey, Peer, 2, 0, reloading));

        harness.Engine.Verify(e => e.ApplyWeaponState(copy.Weapon, loaded, null), Times.Once);
        harness.Engine.Verify(e => e.ApplyWeaponState(copy.Weapon, reloading, loaded), Times.Once);
    }

    [Fact]
    public void AcceptState_ForAHullThatFailedToSpawn_IsDroppedRatherThanHeld()
    {
        var harness = new Harness();
        var shipId = Guid.NewGuid();
        var state = new BattleShipWeaponState(0.3f, 0.1f, 0, 5);
        harness.Replicator.AcceptState(new NetworkShipWeaponState(shipId, WeaponKey, Peer, 1, 0, state));
        int heldBeforeFailure = (int)harness.Inspect()["pendingStates"]!;

        harness.Registry.MarkSpawnFailed(shipId);
        harness.Replicator.Tick(0.01f);
        int heldAfterFailure = (int)harness.Inspect()["pendingStates"]!;
        harness.Replicator.AcceptState(new NetworkShipWeaponState(shipId, WeaponKey, Peer, 2, 0, state));

        Assert.Equal(1, heldBeforeFailure);
        Assert.Equal(0, heldAfterFailure);
        Assert.Equal(0, (int)harness.Inspect()["pendingStates"]!);
        Assert.Equal("state_hull_gone", (string)harness.Inspect()["lastDrop"]!);
    }

    // R7: the departure arrives over the campaign connection, so a weapon state the owner sent before leaving can come after it.
    [Fact]
    public void AcceptState_FromAnOwnerNoLongerInTheMission_IsDropped()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false);
        harness.Replicator.Tick(0.01f);

        harness.Members.Remove(Peer);
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0,
            new BattleShipWeaponState(0.3f, 0.1f, 0, 5)));

        harness.Engine.Verify(e => e.ApplyWeaponState(It.IsAny<MissionObject>(), It.IsAny<BattleShipWeaponState>(),
            It.IsAny<BattleShipWeaponState>()), Times.Never);
        Assert.Equal("state_not_in_mission", (string)harness.Inspect()["lastDrop"]!);
    }

    // #4191 review: a state for a hull whose weapon isn't found yet waits for discovery instead of being dropped as unknown_weapon.
    [Fact]
    public void AcceptState_ForAWeaponNotFoundYet_AppliesOnceDiscoveryFindsIt()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        var loaded = new BattleShipWeaponState(0.3f, 0.1f, 0, 5);
        harness.Replicator.Tick(0.01f);

        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0, loaded));
        harness.Replicator.Tick(0.01f);
        int heldBeforeDiscovery = (int)harness.Inspect()["pendingStates"]!;
        harness.Discover(copy.Ship, copy.Weapon);
        harness.Replicator.Tick(0.01f);

        Assert.Equal(1, heldBeforeDiscovery);
        harness.Engine.Verify(e => e.ApplyWeaponState(copy.Weapon, loaded, null), Times.Once);
        Assert.Equal(0L, (long)harness.Inspect()["statesDropped"]!);
    }

    // #4191 review: a state held before its hull registered stays held while the new stream still looks for the weapon.
    [Fact]
    public void AcceptState_HeldForAHullNotSpawnedYet_StaysHeldUntilItsWeaponIsFound()
    {
        var harness = new Harness();
        var shipId = Guid.NewGuid();
        var loaded = new BattleShipWeaponState(0.3f, 0.1f, 0, 5);
        harness.Replicator.AcceptState(new NetworkShipWeaponState(shipId, WeaponKey, Peer, 1, 0, loaded));

        var copy = harness.Register(Peer, isNpcParty: false, shipId, discovered: false);
        harness.Replicator.Tick(0.01f);
        harness.Discover(copy.Ship, copy.Weapon);
        harness.Replicator.Tick(0.01f);

        harness.Engine.Verify(e => e.ApplyWeaponState(copy.Weapon, loaded, null), Times.Once);
        Assert.Equal(0L, (long)harness.Inspect()["statesDropped"]!);
    }

    // #4191 review: shots for a weapon not found yet wait with the states in arrival order, since no keyframe recreates a missed
    // projectile, and replay once, so the reload state never lands before the shot that caused it.
    [Fact]
    public void AcceptShots_ForAWeaponNotFoundYet_ReplayOnceDiscovered_InArrivalOrderWithTheirStates()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        var applied = new List<string>();
        harness.Engine.Setup(e => e.ReplayWeaponShot(copy.Weapon, It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(), It.IsAny<bool>()))
            .Callback(() => applied.Add("shot"))
            .Returns(true);
        harness.Engine.Setup(e => e.ApplyWeaponState(copy.Weapon, It.IsAny<BattleShipWeaponState>(), It.IsAny<BattleShipWeaponState>()))
            .Callback<MissionObject, BattleShipWeaponState, BattleShipWeaponState>((_, state, _) => applied.Add($"state {state.AmmoCount}"));
        harness.Replicator.Tick(0.01f);

        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0,
            new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Reloading, 4)));
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 2, 0,
            new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Reloading, 3)));
        int heldShots = (int)harness.Inspect()["pendingShots"]!;
        harness.Discover(copy.Ship, copy.Weapon);
        harness.Replicator.Tick(0.01f);
        harness.Replicator.Tick(0.01f);

        Assert.Equal(2, heldShots);
        Assert.Equal(new[] { "shot", "state 4", "shot", "state 3" }, applied);
        Assert.Equal(0L, (long)harness.Inspect()["shotsDropped"]!);
    }

    // #4191 review: held arrivals are checked again on replay, so an authority change while the weapon was missing drops them.
    [Fact]
    public void HeldArrivals_FromAnOwnerWhoLostTheHull_AreDroppedOnReplay()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        harness.Replicator.Tick(0.01f);
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0,
            new BattleShipWeaponState(0.3f, 0.1f, 0, 5)));

        copy.Ship.CurrentAuthority = Own;
        harness.Discover(copy.Ship, copy.Weapon);
        harness.Replicator.Tick(0.01f);

        harness.Engine.Verify(e => e.ReplayWeaponShot(It.IsAny<MissionObject>(), It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(),
            It.IsAny<bool>()), Times.Never);
        Assert.Equal(1L, (long)harness.Inspect()["shotsDropped"]!);
        Assert.Equal(1L, (long)harness.Inspect()["statesDropped"]!);
        Assert.Equal("state_own_hull", (string)harness.Inspect()["lastDrop"]!);
    }

    // #4191 review: a hull that leaves the mission before its weapon is found drops what waited for it.
    [Fact]
    public void HeldArrivals_OfAHullThatLeft_AreDropped()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        harness.Replicator.Tick(0.01f);
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0,
            new BattleShipWeaponState(0.3f, 0.1f, 0, 5)));

        harness.Registry.Remove(copy.Ship.ShipId);
        harness.Replicator.Tick(0.01f);

        Assert.Equal(0, (int)harness.Inspect()["pendingShots"]!);
        Assert.Equal(0, (int)harness.Inspect()["pendingStates"]!);
        Assert.Equal(1L, (long)harness.Inspect()["shotsDropped"]!);
        Assert.Equal("state_hull_gone", (string)harness.Inspect()["lastDrop"]!);
    }

    // F8 review: a weapon never found here keeps only the newest arrivals, in order, instead of the owner's whole firing history.
    [Fact]
    public void HeldArrivals_WhileTheWeaponIsNeverFound_StayBounded_AndKeepTheNewestInOrder()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        var applied = harness.RecordApplied(copy.Weapon);
        harness.Replicator.Tick(0.01f);

        const int fired = 200;
        for (int i = 1; i <= fired; i++)
        {
            harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
            harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, i, 0,
                new BattleShipWeaponState(0.3f, 0.1f, (int)RangedSiegeWeapon.WeaponState.Reloading, i)));
            harness.Replicator.Tick(0.01f);
        }
        var inspect = harness.Inspect();
        int heldCount = (int)inspect["pendingShots"]! + (int)inspect["pendingStates"]!;
        harness.Discover(copy.Ship, copy.Weapon);
        harness.Replicator.Tick(0.01f);

        int keptPairs = BattleShipWeaponReplicator.MaxHeldArrivalsPerShip / 2;
        Assert.Equal(BattleShipWeaponReplicator.MaxHeldArrivalsPerShip, heldCount);
        Assert.Equal("state_hold_overflow", (string)inspect["lastDrop"]!);
        Assert.Equal((long)(fired - keptPairs), (long)inspect["shotsDropped"]!);
        var expected = Enumerable.Range(fired - keptPairs + 1, keptPairs).SelectMany(i => new[] { "shot", $"state {i}" });
        Assert.Equal(expected, applied);
    }

    // F8 review: arrivals from an owner who lost the hull go while the weapon is still missing, not only once it is found.
    [Fact]
    public void HeldArrivals_FromAnOwnerWhoLostTheHull_AreDroppedWhileStillWaiting()
    {
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        harness.Replicator.Tick(0.01f);
        harness.Replicator.AcceptShot(Shot(copy.Ship.ShipId, Peer));
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 1, 0,
            new BattleShipWeaponState(0.3f, 0.1f, 0, 5)));

        copy.Ship.CurrentAuthority = "someone_else";
        harness.Replicator.Tick(0.01f);

        Assert.Equal(0, (int)harness.Inspect()["pendingShots"]!);
        Assert.Equal(0, (int)harness.Inspect()["pendingStates"]!);
        Assert.Equal(1L, (long)harness.Inspect()["shotsDropped"]!);
        Assert.Equal("state_not_authority", (string)harness.Inspect()["lastDrop"]!);
    }

    // F8 review: a delayed state from the hull's previous owner, in the same epoch, can't replace the new owner's held state.
    [Fact]
    public void HeldState_OfTheNewOwner_SurvivesADelayedStateFromThePreviousOwner()
    {
        const string newOwner = "someone_else";
        var harness = new Harness();
        var copy = harness.Register(Peer, isNpcParty: false, discovered: false);
        harness.Replicator.Tick(0.01f);
        copy.Ship.CurrentAuthority = newOwner;
        harness.Replicator.Tick(0.01f);
        var current = new BattleShipWeaponState(0.3f, 0.1f, 0, 4);

        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, newOwner, 1, 0, current));
        harness.Replicator.AcceptState(new NetworkShipWeaponState(copy.Ship.ShipId, WeaponKey, Peer, 9, 0,
            new BattleShipWeaponState(0.3f, 0.1f, 0, 5)));
        harness.Discover(copy.Ship, copy.Weapon);
        harness.Replicator.Tick(0.01f);

        harness.Engine.Verify(e => e.ApplyWeaponState(copy.Weapon, current, null), Times.Once);
        Assert.Equal(1L, (long)harness.Inspect()["statesApplied"]!);
    }

    [Fact]
    public void ShotAndState_KeepTheirFieldsOverTheWire()
    {
        _ = new SurrogateCollection();
        var shipId = Guid.NewGuid();
        var shooterId = Guid.NewGuid();

        var shot = Serializer.DeepClone(Shot(shipId, Peer, shooterAgentId: shooterId));
        var state = Serializer.DeepClone(new NetworkShipWeaponState(shipId, WeaponKey, Peer, 7, 2, new BattleShipWeaponState(0.5f, 0.2f, 7, 3)));

        Assert.Equal(shipId, shot.ShipId);
        Assert.Equal(WeaponKey, shot.WeaponKey);
        Assert.Equal(shooterId, shot.ShooterAgentId);
        Assert.Equal(new Vec3(1f, 2f, 3f), shot.Position);
        Assert.Equal(new Vec3(0f, 1f, 0f), shot.Direction);
        Assert.Equal(62f, shot.Speed);
        Assert.Equal("ballista_projectile", shot.MissileItemId);
        Assert.Equal(7, state.Revision);
        Assert.Equal(2, state.HostEpoch);
        Assert.Equal(0.5f, state.State.Direction);
        Assert.Equal(7, state.State.WeaponState);
        Assert.Equal(3, state.State.AmmoCount);
    }

    [Fact]
    public void Dispose_HandsWeaponSimulationBack()
    {
        var harness = new Harness();

        harness.Replicator.Dispose();

        harness.Engine.Verify(e => e.ClearSimulatedWeapons(), Times.Once);
    }

    private static NetworkShipWeaponShot Shot(Guid shipId, string sender, Guid shooterAgentId = default, string weaponKey = WeaponKey,
        int hostEpoch = HostEpoch, string missileItemId = "ballista_projectile") =>
        new NetworkShipWeaponShot(shipId, weaponKey, sender, hostEpoch, shooterAgentId, new Vec3(1f, 2f, 3f), new Vec3(0f, 1f, 0f),
            Mat3.Identity, 60f, 62f, missileItemId);

    private static Agent CreateAgent() => (Agent)FormatterServices.GetUninitializedObject(typeof(Agent));

    private sealed class Harness
    {
        public Mock<IBattleNetwork> Network { get; } = new Mock<IBattleNetwork>();
        public Mock<INavalShipEngine> Engine { get; } = new Mock<INavalShipEngine>();
        public Mock<INetworkAgentRegistry> Agents { get; } = new Mock<INetworkAgentRegistry>();
        public Mock<INavalHullAuthority> HullAuthority { get; } = new Mock<INavalHullAuthority>();
        public BattleShipArrivals Arrivals { get; } = new BattleShipArrivals();
        public MessageBroker Broker { get; } = new MessageBroker();
        public NetworkShipRegistry Registry { get; } = new NetworkShipRegistry();
        /// <summary>The server-announced mission members the membership gate reads.</summary>
        public List<string> Members { get; } = new List<string>(InMission);
        public BattleShipWeaponReplicator Replicator { get; }

        public Harness()
        {
            var component = new Mock<ICoopMissionComponent>();
            component.SetupGet(c => c.ShipRegistry).Returns(Registry);
            component.SetupGet(c => c.AgentRegistry).Returns(Agents.Object);

            var session = new Mock<IBattleSession>();
            session.SetupGet(s => s.OwnControllerId).Returns(Own);
            session.SetupGet(s => s.HostEpoch).Returns(HostEpoch);
            session.SetupGet(s => s.InstanceId).Returns(Instance);
            session.Setup(s => s.IsOwn(It.IsAny<string>())).Returns((string id) => id == Own);

            var members = new Mock<IMissionContext>();
            members.SetupGet(m => m.ControllersInMission).Returns(() => Members.ToArray());

            Replicator = new BattleShipWeaponReplicator(Network.Object, Broker, session.Object, component.Object, Engine.Object,
                HullAuthority.Object, new HostEpochPolicy(), members.Object, Arrivals);
        }

        /// <summary>A registered hull carrying a ship siege weapon at <see cref="WeaponKey"/>, found now or only once <see cref="Discover"/> runs.</summary>
        public (NetworkShipInfo Ship, MissionObject Weapon) Register(string authority, bool isNpcParty, Guid shipId = default,
            bool discovered = true)
        {
            var ship = new NetworkShipInfo(shipId == default ? Guid.NewGuid() : shipId, authority, "MapEventParty_2", isNpcParty,
                ShipTestHulls.Create(), null);
            Registry.TryRegister(ship);
            MissionObject weapon = ShipTestHulls.CreateWeapon();
            if (discovered) Discover(ship, weapon);
            else Engine.Setup(e => e.TryGetWeapon(ship.Hull, out It.Ref<MissionObject>.IsAny, out It.Ref<string>.IsAny)).Returns(false);
            return (ship, weapon);
        }

        /// <summary>Records, in order, each shot replayed and each state (by ammo count) applied on <paramref name="weapon"/>.</summary>
        public List<string> RecordApplied(MissionObject weapon)
        {
            var applied = new List<string>();
            Engine.Setup(e => e.ReplayWeaponShot(weapon, It.IsAny<NetworkShipWeaponShot>(), It.IsAny<Agent>(), It.IsAny<bool>()))
                .Callback(() => applied.Add("shot"))
                .Returns(true);
            Engine.Setup(e => e.ApplyWeaponState(weapon, It.IsAny<BattleShipWeaponState>(), It.IsAny<BattleShipWeaponState>()))
                .Callback<MissionObject, BattleShipWeaponState, BattleShipWeaponState>((_, state, _) => applied.Add($"state {state.AmmoCount}"));
            return applied;
        }

        /// <summary>Lets the engine find <paramref name="weapon"/> on the hull from the next lookup on.</summary>
        public void Discover(NetworkShipInfo ship, MissionObject weapon)
        {
            string key = WeaponKey;
            Engine.Setup(e => e.TryGetWeapon(ship.Hull, out weapon, out key)).Returns(true);
        }

        /// <summary>The projectile capture's event for a launch of <paramref name="weapon"/>.</summary>
        public void Fire(MissionObject weapon, Agent shooter)
        {
            var missile = (ItemObject)FormatterServices.GetUninitializedObject(typeof(ItemObject));
            missile.StringId = "ballista_projectile";
            Broker.Publish(this, new SiegeWeaponFired((RangedSiegeWeapon)weapon, shooter, new Vec3(1f, 2f, 3f), new Vec3(0f, 1f, 0f),
                Mat3.Identity, 60f, 62f, missile));
        }

        public List<T> Sent<T>() => Network.Invocations
            .Where(invocation => invocation.Method.Name == nameof(IBattleNetwork.SendAll))
            .Select(invocation => invocation.Arguments[0])
            .OfType<T>()
            .ToList();

        public JObject Inspect() => JObject.FromObject(Replicator.Inspect());
    }
}
