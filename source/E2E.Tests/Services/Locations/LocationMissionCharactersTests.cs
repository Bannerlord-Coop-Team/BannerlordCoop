using Common.Network;
using Coop.Api.Messaging;
using E2E.Tests.Util;
using GameInterface.Services.Locations;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

public class LocationMissionCharactersTests : SettlementTestEnvironment
{
    public LocationMissionCharactersTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void GuestReopensWithSameTemplates_OnlyCurrentGroupIsApproved_WithoutChangingHostPopulation()
    {
        var (instance, _) = CreateSettlement("A", "B");
        var template = this.CreateSyncedCharacter();
        var host = EnterLocation(Clients.First(), instance);
        var guest = Clients.Last();
        var owner = new object();
        var replies = new List<NetworkLocationCharacters>();
        var requests = new List<string[]>();
        var visit = EnterLocation(guest, instance, beforeMissionReady: _ =>
        {
            var location = guest.GetRegisteredObject<Location>(instance.Split('|')[1]);
            var service = guest.Resolve<ILocationMissionCharacters>();
            var character = guest.GetRegisteredObject<CharacterObject>(template);
            // An earlier opening collected entries but never became a shared location mission.
            using (service.Capture(owner, () => true))
                location.AddCharacter(LocationRosterSetup.CreateEntry(character));
            using (service.Capture(owner, () => true))
            {
                location.AddCharacter(LocationRosterSetup.CreateEntry(character));
                location.AddCharacter(LocationRosterSetup.CreateEntry(character));
            }
            guest.Resolve<IMessageBroker>().Subscribe<NetworkLocationCharacters>(p => replies.Add(p.What));
        });

        Guid pending = Guid.Empty;
        guest.Call(() =>
        {
            var service = guest.Resolve<ILocationMissionCharacters>();
            // Deliver approval separately so this test stops before native scene-point selection.
            service.Tick((id, ids) => { pending = id; requests.Add(ids); }, _ => { }, _ => { });
            var ids = Assert.Single(requests);
            Assert.Equal(new[] { template, template }, ids);
            guest.Resolve<INetwork>().SendAll(new NetworkLocationCharacters(instance, pending, ids));
        });

        // The mock network flushes the request when the sending call returns.
        guest.Call(() =>
        {
            var service = guest.Resolve<ILocationMissionCharacters>();
            Assert.True(Assert.Single(replies).Approved);
            service.Clear();
            service.Reply(pending, true);
            service.Tick((_, next) => requests.Add(next), _ => { }, _ => { });
            Assert.Single(requests);
            Assert.Empty(visit.Location.GetCharacterList());
        });
        Assert.Empty(host.Location.GetCharacterList());
        Assert.Empty(Server.GetRegisteredObject<Location>(instance.Split('|')[1]).GetCharacterList());
    }
}
