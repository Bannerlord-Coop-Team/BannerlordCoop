using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using Missions;
using Missions.Agents.Packets;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;
using AgentData = Missions.Agents.Packets.AgentData;

namespace E2E.Tests.Services.Missions;

/// <summary>A land battle host's process dies mid-battle and the server promotes its successor (#4861).</summary>
public class CrashedBattleHostTests : MissionTestEnvironment
{
    private readonly Guid ownTroopId = Guid.NewGuid();
    private readonly Guid npcTroopId = Guid.NewGuid();
    private readonly Dictionary<EnvironmentInstance, CoopBattleController> controllers = new();

    private Guid[] TroopIds => new[] { ownTroopId, npcTroopId };

    public CrashedBattleHostTests(ITestOutputHelper output) : base(output) { }

    // The crashed host's own troop and the enemy it ran are frame-locked on the last pose it sent, and their follow targets
    // expire long before the server notices the drop. The successor has to clear that lock when it adopts them.
    [Fact]
    public void CrashedHost_SuccessorClearsTheFrameLockOnAdoptedTroops()
    {
        using var engine = new MissionEngineFixture();
        var (mapEventId, partyIds) = SetupCoopBattle("A", "npc", "B");
        var clients = Clients.ToArray();
        // Party 1 is the enemy no client plays, so the second client takes the third id, an ally of A.
        SetControllerId(clients[1], "B");
        var (a, b) = (clients[0], clients[1]);
        string characterId = CreateRegisteredObject<CharacterObject>();

        try
        {
            foreach (var client in clients)
                OpenMission(engine, client, mapEventId);
            foreach (var id in new[] { "A", "B" })
                foreach (var client in clients)
                    Publish(client, new NetworkMissionPeerEntered(id, mapEventId));
            foreach (var client in clients)
                SpawnHostTroops(client, characterId, partyIds[0], partyIds[1]);
            SendMovement(a, "A", b, "B");

            a.Call(a.Resolve<MockBattleNetwork>().Stop);
            b.Call(() =>
            {
                var interpolator = controllers[b].AgentMovementHandler.Interpolator;
                interpolator.Tick(2f);
                Assert.All(TroopIds, id =>
                {
                    Assert.False(interpolator.TryGetTargetFrame(Info(b, id).Agent, out _, out _, out _));
                    Assert.Equal(AgentMovementLockedState.FrameLocked, Mirror(b, id).MovementLockedState);
                });
            });
            Publish(b, new MissionPeerDisconnected("A", mapEventId));
            Publish(b, new NetworkBattleHostAssigned(mapEventId, "B", Array.Empty<string>(), epoch: 2));

            b.Call(() =>
            {
                AssertFormation(b, ownTroopId, FormationClass.Ranged);
                AssertFormation(b, npcTroopId, FormationClass.Cavalry);
                Assert.All(TroopIds, id => Assert.Equal(AgentMovementLockedState.None, Mirror(b, id).MovementLockedState));
            });
        }
        finally
        {
            foreach (var client in clients)
                client.Call(BattleSpawnGate.EndBattle);
        }
    }

    private void Publish<T>(EnvironmentInstance client, T message) where T : IMessage =>
        client.Call(() => client.Resolve<IMessageBroker>().Publish(this, message));

    // An attacker player's mission with the side's ally team, as the coop launcher's teams stand, with A as the battle host.
    private void OpenMission(MissionEngineFixture engine, EnvironmentInstance client, string mapEventId) => client.Call(() =>
    {
        MockMission mission = CreateConnectedMission(engine, client, mapEventId);
        mission.PlayerTeam = mission.AttackerTeam;
        mission.AddTeam(BattleSideEnum.Attacker);
        mission.AddTeam(BattleSideEnum.Attacker);
        mission.AddTeam(BattleSideEnum.Defender);
        var controller = client.Resolve<CoopBattleController>();
        controller.Session.TryBegin(mapEventId);
        controllers[client] = controller;
        BattleSpawnGate.BeginBattle(mapEventId);
        client.Resolve<IBattleHostRegistry>().Set(mapEventId, new BattleHostAssignment("A", new[] { "B" }, epoch: 1));
    });

    // The records A broadcast for a troop of its own party and an enemy troop it ran, as every client applies them.
    private void SpawnHostTroops(EnvironmentInstance client, string characterId, string hostPartyId, string npcPartyId) =>
        client.Call(() =>
        {
            var records = new[]
            {
                Record(client, ownTroopId, characterId, BattleSideEnum.Attacker, hostPartyId, FormationClass.Ranged, movementId: 1),
                Record(client, npcTroopId, characterId, BattleSideEnum.Defender, npcPartyId, FormationClass.Cavalry, movementId: 2),
            };
            client.Resolve<IMessageBroker>().Publish(this, new NetworkSpawnBattleAgents(records));
        });

    private static BattleAgentSpawnData Record(EnvironmentInstance client, Guid agentId, string characterId,
        BattleSideEnum side, string partyId, FormationClass formation, ushort movementId)
    {
        Assert.True(client.ObjectManager.TryGetObject(partyId, out MobileParty party));
        var mapEventParty = party.Party.MapEventSide.Parties.Single(value => value.Party == party.Party);
        Assert.True(client.ObjectManager.TryGetId(mapEventParty, out var mapEventPartyId));
        return new BattleAgentSpawnData(agentId, characterId, Vec3.Zero, side, 100f, "A", mapEventPartyId, 0,
            new Equipment(), default, null, formationIndex: (int)formation, movementId: movementId, authorityRevision: 1);
    }

    // The sender reports both troops where they stand, and the receiver's follow moves its puppets toward that pose.
    private void SendMovement(EnvironmentInstance sender, string senderId, EnvironmentInstance receiver, string receiverId)
    {
        MovementPacket packet = default;
        sender.Call(() =>
        {
            var infos = TroopIds.Select(id => Info(sender, id)).ToArray();
            packet = new MovementPacket(TroopIds, infos.Select(info => new AgentData(info.Agent)).ToArray(), senderId,
                infos.Select(info => info.AuthorityRevision).ToArray());
        });
        sender.Call(() => sender.Resolve<MockBattleNetwork>().Send(receiverId, packet));
        receiver.Call(() => controllers[receiver].AgentMovementHandler.Interpolator.Tick(1f / 60f));
    }

    private static void AssertFormation(EnvironmentInstance client, Guid agentId, FormationClass formationClass)
    {
        Assert.True(MockFormation.ForShell(Mirror(client, agentId).Formation, out var formation), $"{agentId} lost its formation");
        Assert.Equal(formationClass, formation.FormationClass);
    }

    private static CoopAgentInfo Info(EnvironmentInstance client, Guid agentId)
    {
        Assert.True(client.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(agentId, out var info), $"{agentId} is not registered");
        return info;
    }

    private static MirrorAgent Mirror(EnvironmentInstance client, Guid agentId)
    {
        Assert.True(AgentMirror.TryGet(Info(client, agentId).Agent, out var mirror));
        return mirror;
    }
}
