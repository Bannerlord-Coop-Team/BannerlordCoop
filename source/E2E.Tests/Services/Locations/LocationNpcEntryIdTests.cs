using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.Locations.Patches;
using SandBox;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Checks that puppet binding and roster updates distinguish NPCs with the same template.</summary>
public class LocationNpcEntryIdTests : SettlementTestEnvironment
{
    public LocationNpcEntryIdTests(ITestOutputHelper output) : base(output)
    {
    }

    private (SettlementClientFixture peer, LocationCharacterData data, string partyId) SpawnSecondNpcOnHost()
    {
        var (instanceId, partyIds) = CreateSettlement("A", "B");
        string locationId = instanceId.Split('|')[1];
        var characterId = this.CreateSyncedCharacter();
        this.AddCharacterToLocation(locationId, characterId);
        this.AddCharacterToLocation(locationId, characterId);

        var host = EnterLocation(Clients.First(), instanceId);
        var peer = EnterLocation(Clients.Last(), instanceId);
        LocationCharacterData data = null!;
        host.Instance.Call(() =>
        {
            var agent = host.Mission.SpawnAgent(host.Location.GetCharacterList().Last().GetAgentBuildData());
            Assert.True(host.Instance.Resolve<ILocationPuppetRosterBinder>().TryExtractRosterData(agent, out data));
        });
        return (peer, data, partyIds[1]);
    }

    private NetworkLocationRosterSnapshot BroadcastRosterSnapshot(SettlementClientFixture peer, string partyId)
    {
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(peer.InstanceId.Split('|')[0]);
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            Server.Resolve<SettlementPopulationTracker>().OnPartyEnteredSettlement(settlement, party);
        });

        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLocationRosterSnapshot>());
    }

    [Fact]
    public void PeerBindsSecondNpcFirst_MatchesHostEntryInsteadOfTemplate()
    {
        var (peer, data, _) = SpawnSecondNpcOnHost();
        peer.Instance.Call(() =>
        {
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            var expected = peer.Location.GetCharacterList().Last();
            Assert.True(binder.TryBindOrReconstruct(data, out var bound));
            Assert.Same(expected, bound);
            Assert.Equal(2, peer.Location.GetCharacterList().Count());
        });
    }

    [Fact]
    public void Snapshot_RestoresMissingNpcById_AndRebuiltNpcIsNotDuplicated()
    {
        var (peer, data, partyId) = SpawnSecondNpcOnHost();
        var adds = Server.NetworkSentMessages.GetMessages<NetworkAddLocationCharacter>().ToList();
        Assert.Equal(2, adds.Count);
        var lateAdd = adds[1];
        Assert.NotNull(lateAdd.Data.EntryId);
        Assert.Equal(lateAdd.Data.EntryId, data.EntryId);
        LocationCharacter rebuilt = null!;
        peer.Instance.Call(() =>
        {
            // An active town encounter lets the snapshot's AddEntry notify the mission through ChangeLocation.
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
            // The peer missed the second add, so the puppet has to rebuild that NPC.
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().Last()));
            var first = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out rebuilt));
            // Without the first NPC, only the snapshot can add it back.
            Assert.True(peer.Location._characterList.Remove(first));
        });

        var snapshot = BroadcastRosterSnapshot(peer, partyId);
        Assert.Equal(2, snapshot.Entries.Length);
        Assert.Single(snapshot.Entries, entry => entry.EntryId == lateAdd.Data.EntryId);
        peer.Instance.Call(() =>
        {
            var restored = peer.Location.GetCharacterList().Last();
            Assert.Equal(adds[0].Data.EntryId, SyncedLocationCharacters.GetEntryId(restored));
            var expected = new[] { rebuilt, restored };
            Assert.Equal(expected, peer.Location.GetCharacterList());
            LocationCharacterListPatches.AddLocationCharacter(
                peer.Location, LocationRosterSetup.CreateEntry(rebuilt.Character), lateAdd.Data.EntryId);
            Assert.Equal(expected, peer.Location.GetCharacterList());
        });
    }

    [Fact]
    public void PeerRebuiltAmbientNpc_SurvivesSnapshot()
    {
        var (peer, data, partyId) = SpawnSecondNpcOnHost();
        var firstEntryId = Server.NetworkSentMessages.GetMessages<NetworkAddLocationCharacter>().First().Data.EntryId;
        // A host's local ambience has no server entry id.
        var ambientRecord = new LocationCharacterData(
            data.LocationId, data.CharacterId, null, null, data.SpawnTag, null, null,
            data.CharacterRelation, fixedLocation: false, useCivilianEquipment: true);
        LocationCharacter second = null!;
        LocationCharacter ambient = null!;
        peer.Instance.Call(() =>
        {
            // An active town encounter lets the snapshot's AddEntry notify the mission through ChangeLocation.
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
            // Without the first NPC, only the snapshot can add it back, which shows the snapshot ran.
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().First()));
            second = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(ambientRecord, out ambient));
        });

        BroadcastRosterSnapshot(peer, partyId);

        peer.Instance.Call(() =>
        {
            var restored = peer.Location.GetCharacterList().Last();
            Assert.Equal(firstEntryId, SyncedLocationCharacters.GetEntryId(restored));
            Assert.Equal(new[] { second, ambient, restored }, peer.Location.GetCharacterList());
        });
    }
}
