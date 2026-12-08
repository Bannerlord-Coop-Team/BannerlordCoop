using Common.Util;
using E2E.Tests.Util;
using GameInterface.Services.Companions.Interfaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace E2E.Tests.Services.Companions;

public class CompanionGrievanceConversationHoldTests : SyncTestBase
{
    public CompanionGrievanceConversationHoldTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void GrievanceConversation_HoldsThePlayerPartyFromOpeningUntilItsConsequence()
    {
        var player = CreatePlayer(Clients.First(), "PlayerOne");

        Server.Call(() =>
        {
            var (playerHero, _, playerPartyId) = SetUpGrievance(player);
            var grievances = Server.Resolve<ICompanionGrievanceBehaviorInterface>();
            var tracker = Server.Resolve<ConversationPartyTracker>();

            grievances.OnHourlyTick();
            Assert.False(tracker.IsInOwnPartyConversation(playerPartyId));

            grievances.SetClientConversationActive(playerHero, true);
            Assert.True(tracker.IsInOwnPartyConversation(playerPartyId));

            grievances.CompanionGrievanceConsequence(playerHero, player.HeroId);
            Assert.False(tracker.IsInOwnPartyConversation(playerPartyId));
        });
    }

    [Fact]
    public void GrievanceConversation_CompanionLeavesTheParty_ReleasesThePlayerParty()
    {
        var player = CreatePlayer(Clients.First(), "PlayerOne");

        Server.Call(() =>
        {
            var (playerHero, companion, playerPartyId) = SetUpGrievance(player);
            var grievances = Server.Resolve<ICompanionGrievanceBehaviorInterface>();
            var tracker = Server.Resolve<ConversationPartyTracker>();
            grievances.OnHourlyTick();
            grievances.SetClientConversationActive(playerHero, true);
            Assert.True(tracker.IsInOwnPartyConversation(playerPartyId));

            using (new AllowedThread())
            {
                companion.PartyBelongedTo = null;
            }
            grievances.OnHourlyTick();

            Assert.False(tracker.IsInOwnPartyConversation(playerPartyId));
        });
    }

    [Fact]
    public void GrievanceConversation_PlayerAlreadyInAMapConversation_IsNotOpened()
    {
        var player = CreatePlayer(Clients.First(), "PlayerOne");

        Server.Call(() =>
        {
            var (playerHero, _, playerPartyId) = SetUpGrievance(player);
            var grievances = Server.Resolve<ICompanionGrievanceBehaviorInterface>();
            var tracker = Server.Resolve<ConversationPartyTracker>();
            var engagerKey = new object();
            Assert.True(tracker.TryBeginEngagement(engagerKey, playerPartyId, "lord1", wasAiDisabled: true));

            grievances.OnHourlyTick();
            // No pending conversation was created, so the client's confirmation holds nothing
            grievances.SetClientConversationActive(playerHero, true);
            Assert.False(tracker.IsInOwnPartyConversation(playerPartyId));

            Assert.True(tracker.TryEndEngagement(engagerKey, out _, out _));
            grievances.OnHourlyTick();
            grievances.SetClientConversationActive(playerHero, true);
            Assert.True(tracker.IsInOwnPartyConversation(playerPartyId));
        });
    }

    // Only inside Server.Call. Makes the player a clan and party leader with a companion who has a grievance.
    private (Hero PlayerHero, Hero Companion, string PlayerPartyId) SetUpGrievance(Player player)
    {
        var playerHero = Server.GetRegisteredObject<Hero>(player.HeroId);
        var playerParty = Server.GetRegisteredObject<MobileParty>(player.MobilePartyId);
        Assert.True(Server.ObjectManager.TryGetId(playerParty.Party, out var playerPartyId));
        var companion = GameObjectCreator.CreateInitializedObject<Hero>();
        using (new AllowedThread())
        {
            playerHero.Clan.SetLeader(playerHero);
            playerHero.PartyBelongedTo = playerParty;
            companion.PartyBelongedTo = playerParty;
        }

        var sessionData = Server.Resolve<ISessionCompanionPlayerDataInterface>();
        sessionData.AddPlayerKeys(player.HeroId);
        sessionData.AddHeroGrievance(
            player.HeroId,
            new Grievance(companion, CampaignTime.Now, GrievanceType.NoWage) { HaveGrievance = true });

        return (playerHero, companion, playerPartyId);
    }
}
