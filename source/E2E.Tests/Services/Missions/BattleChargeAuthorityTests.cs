using System;
using System.Linq;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions;
using Missions.Battles;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Only the client driving a horse turns its charge contacts into damage.</summary>
public class BattleChargeAuthorityTests : MissionTestEnvironment
{
    private const string MapEventId = "charge-authority";
    private const float FullHealth = 100f;
    private const int ChargeDamage = 30;

    public BattleChargeAuthorityTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    /// <summary>One client's copies of the horse, its rider and the trampled troop.</summary>
    private sealed record Copy(EnvironmentInstance Client, CoopBattleController Controller,
        MockMission Mission, Agent Horse, Agent Victim)
    {
        public float VictimHealth => AgentMirror.TryGet(Victim, out var mirror) ? mirror.Health : -1f;
    }

    [Fact]
    public void ChargeSeenByEveryClient_DamagesTheVictimOnce()
    {
        using var fixture = new MissionEngineFixture();
        using var contacts = new NativeChargeContacts();
        string instanceId = Guid.NewGuid().ToString();
        Guid riderId = Guid.NewGuid(), horseId = Guid.NewGuid(), victimId = Guid.NewGuid();
        Copy CopyFor(EnvironmentInstance client, string controllerId) =>
            CreateCopy(fixture, client, controllerId, instanceId, riderId, horseId, victimId,
                riderOwner: "driver", horseOwner: "driver");

        var clients = Clients.ToArray();
        Copy driver = CopyFor(clients[0], "driver");
        Copy owner = CopyFor(clients[1], "victim-owner");
        Copy bystander = CopyFor(clients[2], "bystander");

        Charge(owner);
        Charge(bystander);
        Assert.Equal(FullHealth, owner.VictimHealth);

        Charge(driver);

        Assert.Equal(FullHealth - ChargeDamage, owner.VictimHealth);
        Assert.Equal(FullHealth, driver.VictimHealth);
        Assert.Equal(FullHealth, bystander.VictimHealth);
    }

    // Riders can mount a horse that stays registered to another client, so the registration alone picks the wrong client.
    [Theory]
    [InlineData("local", "remote", true, true)]
    [InlineData("remote", "local", true, false)]
    [InlineData("remote", "local", false, true)]
    [InlineData("local", "remote", false, false)]
    public void ChargeAuthority_FollowsTheRider_ThenTheLooseHorsesOwner(
        string riderOwner, string horseOwner, bool ridden, bool damages)
    {
        using var fixture = new MissionEngineFixture();
        using var contacts = new NativeChargeContacts();
        Copy copy = CreateCopy(fixture, Clients.First(), "local",
            instanceId: Guid.NewGuid().ToString(), riderId: Guid.NewGuid(),
            horseId: Guid.NewGuid(), victimId: Guid.NewGuid(),
            riderOwner: riderOwner, horseOwner: horseOwner, victimOwner: "local", ridden: ridden);

        Charge(copy);

        Assert.Equal(damages ? FullHealth - ChargeDamage : FullHealth, copy.VictimHealth);
    }

    private Copy CreateCopy(MissionEngineFixture fixture, EnvironmentInstance client, string controllerId, string instanceId,
        Guid riderId, Guid horseId, Guid victimId, string riderOwner, string horseOwner,
        string victimOwner = "victim-owner", bool ridden = true)
    {
        SetControllerId(client, controllerId);
        Copy copy = null!;
        client.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, client, instanceId);
            var controller = client.Resolve<CoopBattleController>();
            var registry = client.Resolve<INetworkAgentRegistry>();
            AgentControllerType ControllerFor(string owner) =>
                owner == controllerId ? AgentControllerType.AI : AgentControllerType.None;

            BasicCharacterObject character = Game.Current.PlayerTroop;
            var rider = mission.SpawnAgent(new AgentBuildData(character).Controller(ControllerFor(riderOwner)));
            var horse = ridden ? mission.SpawnMount(rider) : mission.SpawnMount();
            var victim = mission.SpawnAgent(new AgentBuildData(character).Controller(ControllerFor(victimOwner)));
            Assert.True(registry.TryRegisterAgent(riderOwner, riderId, rider));
            Assert.True(registry.TryRegisterAgent(horseOwner, horseId, horse));
            Assert.True(registry.TryRegisterAgent(victimOwner, victimId, victim));
            copy = new Copy(client, controller, mission, horse, victim);
        });
        return copy;
    }

    // Raises the engine's charge callback on this client, then lets its damage router send what it routed.
    private static void Charge(Copy copy) => copy.Client.Call(() =>
    {
        BattleSpawnGate.BeginBattle(MapEventId);
        try
        {
            AttackCollisionData collision = default;
            var blow = new Blow(copy.Horse.Index)
            {
                AttackType = AgentAttackType.Collision,
                InflictedDamage = ChargeDamage,
                DamageType = DamageTypes.Blunt
            };
            blow.BlowFlag |= BlowFlags.NoSound;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = -1;
            copy.Mission.Shell.ChargeDamageCallback(ref collision, blow, copy.Horse, copy.Victim);
            copy.Controller.OnPreDisplayMissionTick(0.016f);
        }
        finally
        {
            BattleSpawnGate.EndBattle();
        }
    });

    /// <summary>Replaces the native body of ChargeDamageCallback, which needs combat models, with its final RegisterBlow.</summary>
    private sealed class NativeChargeContacts : IDisposable
    {
        private readonly Harmony harmony = new("e2e.battlecharge.contacts");

        public NativeChargeContacts() => harmony.Patch(
            AccessTools.Method(typeof(Mission), nameof(Mission.ChargeDamageCallback)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(NativeChargeContacts), nameof(Land)), Priority.Last));

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        // Lands the blow only if no production prefix stopped the contact.
        private static bool Land(ref AttackCollisionData collisionData, Blow blow, Agent victim, bool __runOriginal)
        {
            if (__runOriginal) victim.RegisterBlow(blow, in collisionData);
            return false;
        }
    }
}
