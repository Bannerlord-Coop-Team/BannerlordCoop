#if DEBUG
using Common.Commands;
using Coop.Api.Commands;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Armies.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Armies;

public class ArmyJoinCommandTests : MapEventTestBase
{
    public ArmyJoinCommandTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Attach_SendsOneMergedAddAndAttachesThePlayerPartyOnceOnEveryPeer()
    {
        string armyId = TestEnvironment.CreateRegisteredObject<Army>();
        string partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        string kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        RegisterAsPlayerParty("member", heroId, partyId);
        var owner = Clients.First();
        owner.Call(() => Campaign.Current.MainParty = owner.GetRegisteredObject<MobileParty>(partyId));

        CoopCommandResult? result = null;
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<Army>(armyId).LeaderParty;
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            // The server checks that the army belongs to a kingdom.
            leader.ActualClan._kingdom = Server.GetRegisteredObject<Kingdom>(kingdomId);
            party.ActualClan = leader.ActualClan;
            result = Server.Resolve<ICoopCommandRegistry>().ProcessCommand("coop.debug.army.mobile_party_attach",
                new CoopCommandArgsFactory().FromValues(new[] { armyId, partyId }));
        });

        Assert.True(result!.Succeeded, result.Output);
        // The state checks below pass without the merged add, but only it runs the owner's army join, which refreshes its army view.
        Assert.Single(Server.NetworkSentMessages, message =>
            message is NetworkAddMobilePartyInArmy add && add.MobilePartyId == partyId && add.AddPartyToMergedPartiesBool);
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var army = instance.GetRegisteredObject<Army>(armyId);
                var party = instance.GetRegisteredObject<MobileParty>(partyId);
                Assert.Same(army, party.Army);
                Assert.Single(army.Parties, member => member == party);
                Assert.Same(army.LeaderParty, party.AttachedTo);
                Assert.Same(party, Assert.Single(army.LeaderParty.AttachedParties));
            });
        }
    }
}
#endif
