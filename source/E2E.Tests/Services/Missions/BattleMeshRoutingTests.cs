using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Missions.Missiles.Handlers;
using Missions.Missiles.Message;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Phase B headline: two clients over the mesh. A puppet hit on the attacker's client is sent with
/// <c>IBattleNetwork.Send</c> through the <see cref="MeshNetworkRouter"/> to the victim's owner, whose
/// <c>Handle_NetworkApplyBattleDamage</c> applies it.
/// Exercises the real routing, the mesh transport (incl. <c>NetworkApplyBattleDamage</c> serialization), and
/// the owner-authoritative application — none of which a single-client test covers.
/// </summary>
public class BattleMeshRoutingTests : MissionTestEnvironment
{
    public BattleMeshRoutingTests(ITestOutputHelper output) : base(output)
    {
        SetControllerId(Clients.First(), "attacker");
        SetControllerId(Clients.Skip(1).First(), "owner");
        foreach (var client in Clients)
        {
            var mesh = Assert.IsType<MockBattleNetwork>(client.Resolve<IBattleNetwork>());
            mesh.Start();
            mesh.ConnectToInstance("battle-mesh-routing");
        }
    }

    [Fact]
    public void PuppetHit_RoutesOverMesh_AndOnlyTheOwnerAppliesDamage()
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();          // holds the victim as an inert puppet
        var owner = Clients.Skip(1).First();     // controls the real victim
        SetControllerId(attacker, "attacker");
        SetControllerId(owner, "owner");

        var victimId = Guid.NewGuid();
        Agent victimOnOwner = null;
        Agent victimPuppetOnAttacker = null;
        CoopBattleController ownerController = null;
        CoopBattleController attackerController = null;

        // Owner side: the agent it authoritatively controls.
        owner.Call(() =>
        {
            var mock = fixture.CreateMission(owner);
            ownerController = owner.Resolve<CoopBattleController>();
            BasicCharacterObject character = Game.Current.PlayerTroop;
            victimOnOwner = mock.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
            owner.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", victimId, victimOnOwner);
        });

        // Attacker side: the same agent (same network id) replicated as an inert puppet, then "hit".
        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            attackerController = attacker.Resolve<CoopBattleController>();
            BasicCharacterObject character = Game.Current.PlayerTroop;
            victimPuppetOnAttacker = mock.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
            attacker.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", victimId, victimPuppetOnAttacker);

            // What BattleBlowInterceptPatch publishes when a local troop hits a puppet. Damage waits one
            // frame so a guarded OnScoreHit callback from the same collision can cancel it.
            var blow = new Blow(0) { InflictedDamage = 30, DamageType = DamageTypes.Pierce };
            attacker.Resolve<IMessageBroker>().Publish(this, new BattlePuppetHit(victimPuppetOnAttacker, null, blow, default));
            GetDamageRouter(attackerController).Tick(0.016f);
        });

        Assert.True(AgentMirror.TryGet(victimOnOwner, out var ownerMirror));
        Assert.Equal(70f, ownerMirror.Health); // routed over the mesh and applied by the owner

        Assert.True(AgentMirror.TryGet(victimPuppetOnAttacker, out var puppetMirror));
        Assert.Equal(100f, puppetMirror.Health); // never applied on the attacker — the puppet's life is the owner's

        GC.KeepAlive(ownerController);
        GC.KeepAlive(attackerController);
    }

    [Fact]
    public void RoutedMissileHit_GivesTheOwnerTheMissileUsageForTheHitReward()
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();
        var owner = Clients.Skip(1).First();
        // Usage 0 is melee, so only an honoured usage index hands the owner the javelin usage.
        ItemObject javelin = MissileShotReplayTests.CreateItem("routed_missile_javelin", WeaponClass.OneHandedPolearm,
            WeaponFlags.MeleeWeapon, usingTableau: false);
        javelin.AddWeapon(new WeaponComponentData(javelin, WeaponClass.Javelin,
            WeaponFlags.RangedWeapon | WeaponFlags.Consumable), null);
        foreach (var client in Clients)
            Assert.True(client.Resolve<IObjectManager>().AddExisting(javelin.StringId, javelin));

        var victimId = Guid.NewGuid();
        Agent victimOnOwner = null;
        MockMission ownerMission = null;
        WeaponComponentData routedWeapon = null;
        CoopBattleController ownerController = null;
        CoopBattleController attackerController = null;

        owner.Call(() =>
        {
            ownerMission = fixture.CreateMission(owner);
            ownerController = owner.Resolve<CoopBattleController>();
            victimOnOwner = ownerMission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            owner.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", victimId, victimOnOwner);
            ownerMission.RegisteredBlow = (_, _) => routedWeapon = BattleSpawnGate.RoutedAttackerWeapon;
        });

        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            attackerController = attacker.Resolve<CoopBattleController>();
            Agent victimPuppet = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            attacker.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", victimId, victimPuppet);

            const int missileIndex = 42;
            var thrown = new MissionWeapon(javelin, null, null) { CurrentUsageIndex = 1 };
            mock.RegisterMissile(missileIndex, null, thrown);
            var blow = new Blow(0) { InflictedDamage = 30, DamageType = DamageTypes.Pierce };
            blow.WeaponRecord._isMissile = true;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = missileIndex;
            attacker.Resolve<IMessageBroker>().Publish(this, new BattlePuppetHit(victimPuppet, null, blow, default));
            GetDamageRouter(attackerController).Tick(0.016f);
        });

        // A routed missile hit waits out the projectile's presentation before the owner applies it.
        owner.Call(() =>
        {
            for (int i = 0; i < 10; i++)
                GetDamageRouter(ownerController).Tick(0.1f);
        });

        Assert.True(AgentMirror.TryGet(victimOnOwner, out var ownerMirror));
        Assert.Equal(70f, ownerMirror.Health);
        Assert.Same(javelin.Weapons[1], routedWeapon);

        GC.KeepAlive(attackerController);
    }

    [Theory]
    [InlineData(false, 0L, false, false)]
    [InlineData(false, 0L, true, false)]
    [InlineData(true, 0L, false, false)]
    [InlineData(true, 1234L, false, true)]
    public void PuppetHit_SendsTheBlowToTheVictimOwner_AndMissileHintsToTheOtherPeers(
        bool missile, long shotSequence, bool riderKeyedMount, bool expectHint)
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();
        SetControllerId(attacker, "attacker");

        int blowsAtOwner = 0;
        int hintsAtOwner = 0;
        var ownerBroker = Clients.Skip(1).First().Resolve<IMessageBroker>();
        ownerBroker.Subscribe<NetworkApplyBattleDamage>(_ => blowsAtOwner++);
        ownerBroker.Subscribe<NetworkMissileImpactHint>(_ => hintsAtOwner++);

        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            mock.Shell._missilesDictionary = new Dictionary<int, Mission.Missile>();
            var controller = attacker.Resolve<CoopBattleController>();
            Agent puppet = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            Agent victim = riderKeyedMount ? mock.SpawnMount(puppet) : puppet;
            Assert.True(attacker.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", Guid.NewGuid(), puppet));

            const int missileIndex = 42;
            if (shotSequence != 0)
                GetLocalShots(controller)[missileIndex] = (Guid.NewGuid(), shotSequence);

            var blow = new Blow(0) { InflictedDamage = 30, DamageType = DamageTypes.Pierce };
            blow.WeaponRecord._isMissile = missile;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = missile ? missileIndex : -1;
            attacker.Resolve<IMessageBroker>().Publish(this,
                new BattlePuppetHit(victim, null, blow, default, isMount: riderKeyedMount));
            GetDamageRouter(controller).Tick(0.016f);

            var network = Assert.IsType<MockBattleNetwork>(attacker.Resolve<IBattleNetwork>());
            var routed = Assert.Single(network.NetworkSentMessages.OfType<NetworkApplyBattleDamage>());
            Assert.Equal(riderKeyedMount, routed.IsMount);
            var direct = Assert.Single(network.DirectMessageSends);
            Assert.Equal("owner", direct.ControllerId);
            Assert.Same(routed, direct.Message);

            var hints = network.NetworkSentMessages.OfType<NetworkMissileImpactHint>().ToArray();
            if (expectHint)
            {
                var hint = Assert.Single(hints);
                Assert.Equal(shotSequence, hint.MissileShotSequence);
                Assert.Equal(routed.AttackerAgentId, hint.AttackerAgentId);
                Assert.Equal(routed.VictimAgentId, hint.VictimAgentId);
            }
            else
            {
                Assert.Empty(hints);
            }

            GC.KeepAlive(controller);
        });

        Assert.Equal(1, blowsAtOwner);
        Assert.Equal(0, hintsAtOwner);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PuppetHit_OnAVictimThisClientNowOwns_AppliesLocallyWithoutSending(
        bool missile, bool flushAtMissionEnd)
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();
        SetControllerId(attacker, "attacker");
        Agent victim = null;

        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            mock.Shell._missilesDictionary = new Dictionary<int, Mission.Missile>();
            var controller = attacker.Resolve<CoopBattleController>();
            victim = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            var registry = attacker.Resolve<INetworkAgentRegistry>();
            var victimId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("owner", victimId, victim));

            var blow = new Blow(0) { InflictedDamage = 30, DamageType = DamageTypes.Pierce };
            // A missile hit on our own victim already landed natively, so it skips the presentation wait.
            blow.WeaponRecord._isMissile = missile;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = missile ? 42 : -1;
            attacker.Resolve<IMessageBroker>().Publish(this, new BattlePuppetHit(victim, null, blow, default));
            // Authority moves to this client while the blow waits out its guard epoch.
            Assert.True(registry.TryTransferAuthority("attacker", victimId));
            var router = GetDamageRouter(controller);
            if (flushAtMissionEnd)
                router.FlushForMissionEnd();
            else
                router.Tick(0.016f);

            var network = Assert.IsType<MockBattleNetwork>(attacker.Resolve<IBattleNetwork>());
            Assert.Empty(network.NetworkSentMessages.OfType<NetworkApplyBattleDamage>());
            GC.KeepAlive(controller);
        });

        Assert.True(AgentMirror.TryGet(victim, out var mirror));
        Assert.Equal(70f, mirror.Health);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuardedStrikeAgentHit_DoesNotRouteRawBlowDamage(
        bool mounted)
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();
        var owner = Clients.Skip(1).First();
        SetControllerId(attacker, "attacker");
        SetControllerId(owner, "owner");

        var victimId = Guid.NewGuid();
        Agent victimOnOwner = null;
        Agent victimPuppetOnAttacker = null;
        Agent strikerOnAttacker = null;
        CoopBattleController ownerController = null;
        CoopBattleController attackerController = null;
        int routedDamageMessages = 0;

        owner.Call(() =>
        {
            var mock = fixture.CreateMission(owner);
            ownerController = owner.Resolve<CoopBattleController>();
            owner.Resolve<IMessageBroker>()
                .Subscribe<NetworkApplyBattleDamage>(
                    _ => routedDamageMessages++);
            BasicCharacterObject character = Game.Current.PlayerTroop;
            victimOnOwner = mock.SpawnAgent(
                new AgentBuildData(character)
                    .Controller(AgentControllerType.AI));
            if (mounted)
                mock.SpawnMount(victimOnOwner);
            owner.Resolve<INetworkAgentRegistry>()
                .TryRegisterAgent("owner", victimId, victimOnOwner);
        });

        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            attackerController = attacker.Resolve<CoopBattleController>();
            BasicCharacterObject character = Game.Current.PlayerTroop;
            victimPuppetOnAttacker = mock.SpawnAgent(
                new AgentBuildData(character)
                    .Controller(AgentControllerType.None));
            strikerOnAttacker = mock.SpawnAgent(
                new AgentBuildData(character)
                    .Controller(AgentControllerType.AI));
            if (mounted)
            {
                mock.SpawnMount(victimPuppetOnAttacker);
                mock.SpawnMount(strikerOnAttacker);
            }
            var registry = attacker.Resolve<INetworkAgentRegistry>();
            registry.TryRegisterAgent(
                "owner",
                victimId,
                victimPuppetOnAttacker);
            registry.TryRegisterAgent(
                "attacker",
                Guid.NewGuid(),
                strikerOnAttacker);

            var blow = new Blow(strikerOnAttacker.Index)
            {
                InflictedDamage = 36,
                DamageType = DamageTypes.Pierce
            };
            var collisionData = new AttackCollisionData
            {
                _collisionResult =
                    (int)CombatCollisionResult.StrikeAgent
            };
            attacker.Resolve<IMessageBroker>().Publish(
                this,
                new BattlePuppetHit(
                    victimPuppetOnAttacker,
                    strikerOnAttacker,
                    blow,
                    collisionData));
            GetBattleComponent(attackerController)
                .AgentActionHandler.ObserveBlockedHit(
                    victimPuppetOnAttacker,
                    strikerOnAttacker,
                    isBlocked: true,
                    in blow,
                    in collisionData);
            GetDamageRouter(attackerController).Tick(0.016f);
        });

        Assert.Equal(0, routedDamageMessages);
        Assert.True(AgentMirror.TryGet(victimOnOwner, out var ownerMirror));
        Assert.Equal(100f, ownerMirror.Health);
        Assert.True(
            AgentMirror.TryGet(
                victimPuppetOnAttacker,
                out var puppetMirror));
        Assert.Equal(100f, puppetMirror.Health);

        GC.KeepAlive(ownerController);
        GC.KeepAlive(attackerController);
    }

    [Fact]
    public void CleanGuardWithoutCandidate_DoesNotCancelFollowingDamage()
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();
        var owner = Clients.Skip(1).First();
        SetControllerId(attacker, "attacker");
        SetControllerId(owner, "owner");

        var victimId = Guid.NewGuid();
        Agent victimOnOwner = null;
        Agent victimPuppetOnAttacker = null;
        Agent strikerOnAttacker = null;
        CoopBattleController ownerController = null;
        CoopBattleController attackerController = null;

        owner.Call(() =>
        {
            var mock = fixture.CreateMission(owner);
            ownerController = owner.Resolve<CoopBattleController>();
            victimOnOwner = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(AgentControllerType.AI));
            owner.Resolve<INetworkAgentRegistry>()
                .TryRegisterAgent(
                    "owner",
                    victimId,
                    victimOnOwner);
        });

        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            attackerController =
                attacker.Resolve<CoopBattleController>();
            victimPuppetOnAttacker = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(AgentControllerType.None));
            strikerOnAttacker = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(AgentControllerType.AI));
            var registry =
                attacker.Resolve<INetworkAgentRegistry>();
            registry.TryRegisterAgent(
                "owner",
                victimId,
                victimPuppetOnAttacker);
            registry.TryRegisterAgent(
                "attacker",
                Guid.NewGuid(),
                strikerOnAttacker);

            var guardedBlow =
                new Blow(strikerOnAttacker.Index);
            var guardedCollision = new AttackCollisionData
            {
                _collisionResult =
                    (int)CombatCollisionResult.Blocked
            };
            GetBattleComponent(attackerController)
                .AgentActionHandler.ObserveBlockedHit(
                    victimPuppetOnAttacker,
                    strikerOnAttacker,
                    isBlocked: true,
                    in guardedBlow,
                    in guardedCollision);

            var damagingBlow = new Blow(
                strikerOnAttacker.Index)
            {
                InflictedDamage = 36,
                DamageType = DamageTypes.Cut
            };
            var damagingCollision = new AttackCollisionData
            {
                _collisionResult =
                    (int)CombatCollisionResult.StrikeAgent
            };
            attacker.Resolve<IMessageBroker>().Publish(
                this,
                new BattlePuppetHit(
                    victimPuppetOnAttacker,
                    strikerOnAttacker,
                    damagingBlow,
                    damagingCollision));
            GetDamageRouter(attackerController).Tick(0.016f);
        });

        Assert.True(
            AgentMirror.TryGet(
                victimOnOwner,
                out var ownerMirror));
        Assert.Equal(64f, ownerMirror.Health);

        GC.KeepAlive(ownerController);
        GC.KeepAlive(attackerController);
    }

    [Fact]
    public void GuardedMissilePuppetHit_KeepsLocalShotForTheBouncedItemWithoutRoutingDamage()
    {
        using var fixture = new MissionEngineFixture();
        var attacker = Clients.First();
        SetControllerId(attacker, "attacker");

        attacker.Call(() =>
        {
            var mock = fixture.CreateMission(attacker);
            mock.Shell._missilesDictionary =
                new Dictionary<int, Mission.Missile>();
            var controller = attacker.Resolve<CoopBattleController>();
            var registry = attacker.Resolve<INetworkAgentRegistry>();
            Agent victim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(AgentControllerType.None));
            Agent shooter = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(AgentControllerType.AI));
            Guid victimId = Guid.NewGuid();
            Guid shooterId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent(
                "victim-owner",
                victimId,
                victim));
            Assert.True(registry.TryRegisterAgent(
                "attacker",
                shooterId,
                shooter));

            BattleDamageRouter damageRouter =
                GetDamageRouter(controller);
            ICoopMissionComponent component =
                GetBattleComponent(controller);
            var missileHandler = Assert.IsType<MissileHandler>(
                component.MissileHandler);
            const int missileIndex = 42;
            const long shotSequence = 1234;
            GetLocalShots(controller)[missileIndex] = (shooterId, shotSequence);

            var blow = new Blow(shooter.Index)
            {
                InflictedDamage = 36,
                DamageType = DamageTypes.Pierce
            };
            blow.WeaponRecord._isMissile = true;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex =
                missileIndex;
            var collisionData = new AttackCollisionData
            {
                _collisionResult =
                    (int)CombatCollisionResult.StrikeAgent
            };

            attacker.Resolve<IMessageBroker>().Publish(
                this,
                new BattlePuppetHit(
                    victim,
                    shooter,
                    blow,
                    collisionData));
            component.AgentActionHandler.ObserveBlockedHit(
                victim,
                shooter,
                isBlocked: true,
                in blow,
                in collisionData);
            damageRouter.Tick(0.016f);

            var network = Assert.IsType<MockBattleNetwork>(
                attacker.Resolve<IBattleNetwork>());
            Assert.Equal(
                0,
                network.NetworkSentMessages
                    .GetMessageCount<NetworkApplyBattleDamage>());
            Assert.True(missileHandler.TryGetLocalShot(
                missileIndex,
                out Guid keptShooterId,
                out long keptShotSequence));
            Assert.Equal(shooterId, keptShooterId);
            Assert.Equal(shotSequence, keptShotSequence);

            GC.KeepAlive(controller);
        });
    }

    private static BattleDamageRouter GetDamageRouter(
        CoopBattleController controller)
    {
        FieldInfo damageRouterField =
            typeof(CoopBattleController).GetField(
                "damageRouter",
                BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(damageRouterField);
        return Assert.IsType<BattleDamageRouter>(
            damageRouterField.GetValue(controller));
    }

    private static Dictionary<int, (Guid AgentId, long ShotSequence)> GetLocalShots(
        CoopBattleController controller)
    {
        var missileHandler = Assert.IsType<MissileHandler>(GetBattleComponent(controller).MissileHandler);
        FieldInfo localShotsField = typeof(MissileHandler).GetField(
            "localShots",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(localShotsField);
        return Assert.IsType<Dictionary<int, (Guid AgentId, long ShotSequence)>>(
            localShotsField.GetValue(missileHandler));
    }

    private static ICoopMissionComponent GetBattleComponent(
        CoopBattleController controller)
    {
        BattleDamageRouter damageRouter =
            GetDamageRouter(controller);
        FieldInfo componentField = typeof(BattleDamageRouter).GetField(
            "coopMissionComponent",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(componentField);
        return Assert.IsAssignableFrom<ICoopMissionComponent>(
            componentField.GetValue(damageRouter));
    }
}
