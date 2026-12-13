using Common.Util;
using Common.Logging;
using Common.Messaging;
using Coop.Core.Server.Services.Instances;
using E2E.Tests.Util;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Messages;
using HarmonyLib;
using Moq;
using SandBox;
using SandBox.Missions.MissionLogics;
using System.IO;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>
/// Verifies that mutations of <see cref="Location"/>'s character list are server authoritative
/// and synced to every client
/// </summary>
public class LocationCharacterListSyncTests : IDisposable
{
    SettlementTestEnvironment TestEnvironment { get; }
    public LocationCharacterListSyncTests(ITestOutputHelper output)
    {
        TestEnvironment = new SettlementTestEnvironment(output);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    /// <summary>
    /// Creates a character registered on the server and all clients. Network created characters
    /// do not carry the body property range vanilla loads from xml, which building the roster
    /// entry on clients requires, so it is initialized on every client.
    /// </summary>
    private string CreateSyncedCharacter()
    {
        var characterId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        foreach (var client in TestEnvironment.Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));

                using (new AllowedThread())
                {
                    character.BodyPropertyRange = new MBBodyProperty();
                }
            });
        }

        return characterId;
    }

    /// <summary>
    /// Builds a roster entry for the given character on the server and adds it to the location
    /// through the patched mutator so the addition broadcasts to clients.
    /// </summary>
    private void AddCharacterToLocation(string locationId, string characterId)
    {
        var server = TestEnvironment.Server;

        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.True(server.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));

            var locationCharacter = LocationCharacterFactory.Create(
                character,
                originParty: null,
                specialItem: null,
                spawnTag: "sp_notable",
                actionSetCode: null,
                behaviorsMethodName: null,
                characterRelation: (int)LocationCharacter.CharacterRelations.Neutral,
                fixedLocation: false,
                useCivilianEquipment: true);

            location.AddCharacter(locationCharacter);
        });
    }

    private (SettlementClientFixture host, Location serverLocation) EnterMissionWithSyncedNpcs(int count, params string[] controllerIds)
    {
        var (instanceId, _) = TestEnvironment.CreateSettlement(controllerIds);
        string locationId = instanceId.Split('|')[1];
        var characterId = CreateSyncedCharacter();
        for (int index = 0; index < count; index++) AddCharacterToLocation(locationId, characterId);
        var host = TestEnvironment.EnterLocation(TestEnvironment.Clients.First(), instanceId);
        return (host, TestEnvironment.Server.GetRegisteredObject<Location>(locationId));
    }

    private static LocationCharacterData SpawnLastNpcAndGetRosterData(SettlementClientFixture host)
    {
        LocationCharacterData data = null!;
        host.Instance.Call(() =>
        {
            var agent = host.Mission.SpawnAgent(host.Location.GetCharacterList().Last().GetAgentBuildData());
            Assert.True(host.Instance.Resolve<ILocationPuppetRosterBinder>().TryExtractRosterData(agent, out data));
        });
        return data;
    }

    [Fact]
    public void ServerAddLocationCharacter_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = CreateSyncedCharacter();

        // Act
        AddCharacterToLocation(locationId, characterId);

        // Assert
        Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
        Assert.Single(serverLocation.GetCharacterList());

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));

            var locationCharacter = Assert.Single(location.GetCharacterList());
            Assert.True(client.ObjectManager.TryGetId(locationCharacter.Character, out var clientCharacterId));
            Assert.Equal(characterId, clientCharacterId);
        }
    }

    [Fact]
    public void FixedTownNpcPopulation_SyncsAllClientsWithoutDuplicates()
    {
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = CreateSyncedCharacter();
        string xmlPath = Path.Combine(Path.GetTempPath(), $"fixed-town-npcs-{Guid.NewGuid():N}.xml");

        try
        {
            server.Call(() =>
            {
                Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));

                var locationComplex = new LocationComplex();
                locationComplex._locations.Add("tavern", location);
                var settlement = new Settlement(new TextObject("Test Town"), locationComplex, null);

                File.WriteAllText(xmlPath, $@"
<NPCCharacters>
  <NPCCharacter id=""{characterId}"" coop_settlement=""{settlement.StringId}"" />
</NPCCharacters>");

                var logger = LogManager.GetLogger<FixedTownNpcService>();
                var service = new FixedTownNpcService(
                    logger,
                    server.ObjectManager,
                    () => xmlPath);

                service.Populate(settlement);
                service.Populate(settlement);

                Assert.Single(location.GetCharacterList());
            });

            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
            Assert.Single(serverLocation.GetCharacterList());

            foreach (var client in TestEnvironment.Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
                Assert.Single(location.GetCharacterList());
            }
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    [Fact]
    public void MissionNpcPassageMove_KeepsServerEntry()
    {
        var otherId = TestEnvironment.CreateRegisteredObject<Location>();
        var (host, serverLocation) = EnterMissionWithSyncedNpcs(1, "A");
        var serverEntry = Assert.Single(serverLocation.GetCharacterList());
        host.Instance.Call(() =>
        {
            Campaign.Current.LocationEncounter = new TownEncounter(host.Settlement);
            var other = host.Instance.GetRegisteredObject<Location>(otherId);
            var entry = Assert.Single(host.Location.GetCharacterList());
            using var calls = new MethodCallRecorder(Priority.First, true,
                AccessTools.Method(typeof(Location), nameof(Location.RemoveLocationCharacter)),
                AccessTools.Method(typeof(LocationComplex), nameof(LocationComplex.ChangeLocation)));
            LocationComplex.Current.ChangeLocation(entry, host.Location, other);
            Assert.Contains(nameof(Location.RemoveLocationCharacter), calls.CallsFor(host.Instance));
            Assert.Same(entry, Assert.Single(other.GetCharacterList()));
        });

        Assert.Same(serverEntry, Assert.Single(serverLocation.GetCharacterList()));
        Assert.Empty(host.Location.GetCharacterList());
    }

    [Fact]
    public void ClientRemovesMissionNpc_AfterMembershipEnds_KeepsRoster()
    {
        var (host, serverLocation) = EnterMissionWithSyncedNpcs(1, "A");
        var server = TestEnvironment.Server;
        server.Call(() => Assert.True(server.Resolve<IMissionManager>().TryLeaveMission(
            host.Instance.NetPeer, host.ControllerId, host.InstanceId, out _)));

        host.Instance.Call(() => host.Location.RemoveLocationCharacter(Assert.Single(host.Location.GetCharacterList())));

        Assert.Single(serverLocation.GetCharacterList());
        Assert.Single(host.Location.GetCharacterList());
    }

    [Fact]
    public void NonHostMissionMember_RequestsNpcRemoval_KeepsServerAndClientRosters()
    {
        var (host, serverLocation) = EnterMissionWithSyncedNpcs(1, "A", "B");
        var peer = TestEnvironment.EnterLocation(TestEnvironment.Clients.Last(), host.InstanceId);
        var data = SpawnLastNpcAndGetRosterData(host);
        var server = TestEnvironment.Server;

        // During handoff the former host can still have IsLocalHostConfirmed after the server promotes its successor.
        server.Call(() => server.Resolve<IMessageBroker>().Publish(peer.Instance.NetPeer,
            new NetworkRequestRemoveLocationCharacter(data.LocationId, data.EntryId)));

        Assert.Single(serverLocation.GetCharacterList());
        Assert.Single(host.Location.GetCharacterList());
        Assert.Single(peer.Location.GetCharacterList());
    }

    [Fact]
    public void PeerBindsSecondNpcFirst_MatchesHostEntryInsteadOfTemplate()
    {
        var (host, _) = EnterMissionWithSyncedNpcs(2, "A", "B");
        var peer = TestEnvironment.EnterLocation(TestEnvironment.Clients.Last(), host.InstanceId);
        var data = SpawnLastNpcAndGetRosterData(host);
        peer.Instance.Call(() =>
        {
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out var bound));
            Assert.Same(peer.Location.GetCharacterList().Last(), bound);
        });
    }

    [Fact]
    public void PeerRebuiltNpc_KeepsIdThroughSnapshotAndAdd()
    {
        var (host, _) = EnterMissionWithSyncedNpcs(2, "A", "B");
        var peer = TestEnvironment.EnterLocation(TestEnvironment.Clients.Last(), host.InstanceId);
        var data = SpawnLastNpcAndGetRosterData(host);
        peer.Instance.Call(() =>
        {
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().Last()));
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out var rebuilt));
            var broker = peer.Instance.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkLocationRosterSnapshot(peer.InstanceId.Split('|')[0], new[] { data }));
            Assert.Same(rebuilt, Assert.Single(peer.Location.GetCharacterList()));
            broker.Publish(this, new NetworkAddLocationCharacter(data));
            Assert.Same(rebuilt, Assert.Single(peer.Location.GetCharacterList()));
        });
    }

    [Fact]
    public void OnAgentRemoved_SecondNpcOfSameTemplate_KeepsFirstOnServerAndBothClients()
    {
        var (host, serverLocation) = EnterMissionWithSyncedNpcs(2, "A", "B");
        var peer = TestEnvironment.EnterLocation(TestEnvironment.Clients.Last(), host.InstanceId);
        var serverSurvivor = serverLocation.GetCharacterList().First();
        var hostSurvivor = host.Location.GetCharacterList().First();
        var peerSurvivor = peer.Location.GetCharacterList().First();

        host.Instance.Call(() =>
        {
            Campaign.Current.LocationEncounter = new TownEncounter(host.Settlement);
            var victim = host.Mission.SpawnAgent(host.Location.GetCharacterList().Last().GetAgentBuildData());
            var logic = ObjectHelper.SkipConstructor<MissionLocationLogic>();
            logic.OnAgentRemoved(victim, null, AgentState.Killed, default);
        });

        Assert.Same(serverSurvivor, Assert.Single(serverLocation.GetCharacterList()));
        Assert.Same(hostSurvivor, Assert.Single(host.Location.GetCharacterList()));
        Assert.Same(peerSurvivor, Assert.Single(peer.Location.GetCharacterList()));
        Mock.Get(host.Instance.CampaignMissionContext).Verify(mission => mission.OnCharacterLocationChanged(
            It.IsAny<LocationCharacter>(), host.Location, null), Times.Never);
    }

    [Fact]
    public void ServerRemoveLocationCharacter_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = CreateSyncedCharacter();

        AddCharacterToLocation(locationId, characterId);

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.Single(location.GetCharacterList());
        }

        // Act
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));

            var locationCharacter = Assert.Single(location.GetCharacterList());
            location.RemoveLocationCharacter(locationCharacter);
        });

        // Assert
        Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
        Assert.Empty(serverLocation.GetCharacterList());

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.Empty(location.GetCharacterList());
        }
    }

    [Fact]
    public void ServerRemoveAllCharacters_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();

        AddCharacterToLocation(locationId, CreateSyncedCharacter());
        AddCharacterToLocation(locationId, CreateSyncedCharacter());

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.Equal(2, location.GetCharacterList().Count());
        }

        // Act
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));

            location.RemoveAllCharacters();
        });

        // Assert
        Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
        Assert.Empty(serverLocation.GetCharacterList());

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.Empty(location.GetCharacterList());
        }
    }

    [Fact]
    public void ServerRemoveAllCharactersPredicate_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var removedCharacterId = CreateSyncedCharacter();
        var keptCharacterId = CreateSyncedCharacter();

        AddCharacterToLocation(locationId, removedCharacterId);
        AddCharacterToLocation(locationId, keptCharacterId);

        // Act
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.True(server.ObjectManager.TryGetObject<CharacterObject>(removedCharacterId, out var removedCharacter));

            location.RemoveAllCharacters(locationCharacter => locationCharacter.Character == removedCharacter);
        });

        // Assert
        Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
        var serverCharacter = Assert.Single(serverLocation.GetCharacterList());
        Assert.True(server.ObjectManager.TryGetId(serverCharacter.Character, out var serverCharacterId));
        Assert.Equal(keptCharacterId, serverCharacterId);

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));

            var locationCharacter = Assert.Single(location.GetCharacterList());
            Assert.True(client.ObjectManager.TryGetId(locationCharacter.Character, out var clientCharacterId));
            Assert.Equal(keptCharacterId, clientCharacterId);
        }
    }

    [Fact]
    public void ClientAddLocationCharacter_DoesNothing()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var client1 = TestEnvironment.Clients.First();
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();

        // Act
        client1.Call(() =>
        {
            Assert.True(client1.ObjectManager.TryGetObject<Location>(locationId, out var location));

            // Synced heroes are not linked to their character on clients, so the hero backed
            // character is built locally the same way the environment sets up each main hero.
            CharacterObject heroCharacter;
            using (new AllowedThread())
            {
                heroCharacter = GameObjectCreator.CreateInitializedObject<CharacterObject>();

                // Building the roster entry derives a face seed from the character's StringId;
                // a locally built (unregistered) character has none, so assign one.
                heroCharacter.StringId = "client_hero";

                heroCharacter.Culture.DefaultBattleEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
                heroCharacter.Culture.DefaultStealthEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
                heroCharacter.Culture.DefaultStealthEquipmentRoster.AllEquipments[0]._itemSlots[0].Item = GameObjectCreator.CreateInitializedObject<ItemObject>();

                var hero = HeroCreator.CreateSpecialHero(heroCharacter);
                heroCharacter.HeroObject = hero;
            }

            var locationCharacter = LocationCharacterFactory.Create(
                heroCharacter,
                originParty: null,
                specialItem: null,
                spawnTag: "sp_notable",
                actionSetCode: null,
                behaviorsMethodName: null,
                characterRelation: (int)LocationCharacter.CharacterRelations.Neutral,
                fixedLocation: false,
                useCivilianEquipment: true);

            location.AddCharacter(locationCharacter);

            // Client mutations of hero entries are blocked; the entry never enters the local list.
            Assert.Empty(location.GetCharacterList());
        });

        // Assert
        Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
        Assert.Empty(serverLocation.GetCharacterList());

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.Empty(location.GetCharacterList());
        }
    }
}
