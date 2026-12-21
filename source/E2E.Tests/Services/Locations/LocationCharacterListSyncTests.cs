using Common;
using Common.Logging;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Messages;
using System.IO;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Checks that only the server changes the synced roster and every client receives those changes.</summary>
public class LocationCharacterListSyncTests : IDisposable
{
    E2ETestEnvironment TestEnvironment { get; }

    private readonly struct DeferredLocationRegistration : IEvent { }

    public LocationCharacterListSyncTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    [Fact]
    public void ServerAddLocationCharacter_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = TestEnvironment.CreateSyncedCharacter();

        // Act
        TestEnvironment.AddCharacterToLocation(locationId, characterId);

        // Assert
        Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var serverLocation));
        var serverEntry = Assert.Single(serverLocation.GetCharacterList());
        var entryId = server.Resolve<ILocationNpcRoster>().GetEntryId(serverEntry);
        Assert.NotNull(entryId);

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));

            var locationCharacter = Assert.Single(location.GetCharacterList());
            var roster = client.Resolve<ILocationNpcRoster>();
            Assert.Equal(entryId, roster.GetEntryId(locationCharacter));
            // Each instance keeps its own roster, so the server's entry object is unknown here.
            Assert.Null(roster.GetEntryId(serverEntry));
            Assert.True(client.ObjectManager.TryGetId(locationCharacter.Character, out var clientCharacterId));
            Assert.Equal(characterId, clientCharacterId);
        }
    }

    [Fact]
    public void FixedTownNpcPopulation_SyncsAllClientsWithoutDuplicates()
    {
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = TestEnvironment.CreateSyncedCharacter();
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
    public void ServerRemoveLocationCharacter_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = TestEnvironment.CreateSyncedCharacter();

        TestEnvironment.AddCharacterToLocation(locationId, characterId);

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
    public void ServerRemoveOfSameTemplateNpc_ClientRemovesThatEntryWhenOrderDiffers()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var client = TestEnvironment.Clients.First();
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var characterId = TestEnvironment.CreateSyncedCharacter();
        TestEnvironment.AddCharacterToLocation(locationId, characterId);
        TestEnvironment.AddCharacterToLocation(locationId, characterId);

        Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var clientLocation));
        // A puppet rebuild or snapshot restore can leave a client's same-template entries in another order.
        client.Call(() => clientLocation._characterList.Reverse());

        // Act
        string? survivorId = null;
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));
            var entries = location.GetCharacterList().ToList();
            survivorId = server.Resolve<ILocationNpcRoster>().GetEntryId(entries[1]);
            location.RemoveLocationCharacter(entries[0]);
        });

        // Assert
        Assert.NotNull(survivorId);
        var survivor = Assert.Single(clientLocation.GetCharacterList());
        Assert.Equal(survivorId, client.Resolve<ILocationNpcRoster>().GetEntryId(survivor));
    }

    [Fact]
    public void HeroRemovalWithoutEntryId_ClientRemovesTheHeroByTemplate()
    {
        var client = TestEnvironment.Clients.First();
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
        string heroId = null!;
        client.Call(() =>
        {
            var heroCharacter = LocationRosterSetup.CreateClientHeroCharacter();
            heroId = heroCharacter.StringId;
            Assert.True(client.ObjectManager.AddExisting(heroCharacter.StringId, heroCharacter));
            var entry = LocationRosterSetup.CreateEntry(heroCharacter);
            location._characterList = new List<LocationCharacter> { entry };
            client.Resolve<ILocationNpcRoster>().Register(entry, null);
        });

        client.SimulateMessage(this,
            new NetworkRemoveLocationCharacter(locationId, heroId, null, agentAlreadyRemoved: false));

        Assert.Empty(location.GetCharacterList());
    }

    [Fact]
    public void ServerRemoveAllCharacters_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();

        TestEnvironment.AddCharacterToLocation(locationId, TestEnvironment.CreateSyncedCharacter());
        TestEnvironment.AddCharacterToLocation(locationId, TestEnvironment.CreateSyncedCharacter());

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
    public void RemoveAllReceive_ClearsLocationRegisteredByEarlierGameThreadWork()
    {
        var client = TestEnvironment.Clients.First();
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        TestEnvironment.AddCharacterToLocation(locationId, TestEnvironment.CreateSyncedCharacter());
        Assert.True(client.ObjectManager.TryGetObject<Location>(locationId, out var location));
        var roster = client.Resolve<ILocationNpcRoster>();
        string? listedId = null;
        client.Call(() => listedId = roster.GetEntryId(location.GetCharacterList().Single()));
        Assert.NotNull(listedId);
        client.Call(() => Assert.True(client.ObjectManager.Remove(location)));
        bool? registered = null;
        void Register(MessagePayload<DeferredLocationRegistration> _)
            => GameThread.RunSafe(() => registered = client.ObjectManager.AddExisting(locationId, location));
        var messages = client.Resolve<IMessageBroker>();
        messages.Subscribe<DeferredLocationRegistration>(Register);
        try
        {
            // Both are delivered off the game thread, so the location is registered only when the game thread is pumped.
            client.SimulateMessage(this, new DeferredLocationRegistration(), markGameThread: false);
            client.SimulateMessage(this, new NetworkRemoveAllLocationCharacters(locationId, entryIds: null), markGameThread: false);
            Assert.Single(location.GetCharacterList());

            client.PumpGameThread();
            Assert.True(registered);
        }
        finally
        {
            messages.Unsubscribe<DeferredLocationRegistration>(Register);
        }

        Assert.Empty(location.GetCharacterList());
        // No server ids came, so only the receiver's own roster can record this removal.
        client.Call(() => Assert.True(roster.WasRemoved(listedId)));
    }

    [Fact]
    public void ServerRemoveAllCharactersPredicate_SyncAllClients()
    {
        // Arrange
        var server = TestEnvironment.Server;
        var locationId = TestEnvironment.CreateRegisteredObject<Location>();
        var removedCharacterId = TestEnvironment.CreateSyncedCharacter();
        var keptCharacterId = TestEnvironment.CreateSyncedCharacter();

        TestEnvironment.AddCharacterToLocation(locationId, removedCharacterId);
        TestEnvironment.AddCharacterToLocation(locationId, keptCharacterId);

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

            var heroCharacter = LocationRosterSetup.CreateClientHeroCharacter();
            location.AddCharacter(LocationRosterSetup.CreateEntry(heroCharacter));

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
