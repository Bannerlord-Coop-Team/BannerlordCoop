using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercises both party deliveries before and after the owner's accept acknowledgement.</summary>
public class VillageCommonsPartyTests
{
    private readonly ITestOutputHelper output;

    public VillageCommonsPartyTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void OnlyTheOwnerBindsAndTracksTheEscortAndItsLaterPursuers()
    {
        using var environment = new E2ETestEnvironment(output);
        var scenario = new QuestScenario(environment, giver => new Issue(giver));
        var server = scenario.Server;
        var owner = scenario.ClientA;
        var herdersId = environment.CreateRegisteredObject<MobileParty>();
        var rivalId = environment.CreateRegisteredObject<MobileParty>();
        var mirror = (Quest)scenario.AttachQuest(server, _ => (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest)));
        var local = (Quest)scenario.AttachQuest(owner, _ => (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest)));

        // The first message leaves the server during accept, before the client learns the ownership decision.
        server.Call(() =>
        {
            Assert.True(server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
            mirror._herdersMobileParty = server.GetRegisteredObject<MobileParty>(herdersId);
            server.Resolve<IVillageCommonsParties>().TrackAndSend(mirror);
        });
        owner.Call(() =>
        {
            Assert.True(owner.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
            Assert.Same(owner.GetRegisteredObject<MobileParty>(herdersId), local._herdersMobileParty);
            Assert.True(local.IsTracked(local._herdersMobileParty));
            Assert.Null(local._rivalMobileParty);
        });

        server.Call(() =>
        {
            mirror._rivalMobileParty = server.GetRegisteredObject<MobileParty>(rivalId);
            server.Resolve<IVillageCommonsParties>().TrackAndSend(mirror);
        });
        owner.Call(() =>
        {
            Assert.Same(owner.GetRegisteredObject<MobileParty>(rivalId), local._rivalMobileParty);
            Assert.True(local.IsTracked(local._rivalMobileParty));
            Assert.True(local.IsTracked(local._herdersMobileParty));
        });
        Assert.Empty(scenario.ClientB.InternalMessages.GetMessages<NetworkVillageCommonsParties>());
    }
}
