using Coop.Api.Messaging;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Heroes.Messages.LordConversations;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Heroes;

/// <summary>
/// A defeated lord can still lead his own party or have joined another by the time the capture answer arrives.
/// </summary>
public class LordConversationPrisonerSyncTests : MapEventTestBase
{
    public LordConversationPrisonerSyncTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void TakeLordPrisoner_LordStillLeadingHisParty_BecomesThePlayersPrisoner()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("PlayerOne");
        var lordHeroId = CreateLord();

        PublishFromClient(playerPartyId, lordHeroId);

        AssertCaptivity(Server, lordHeroId, playerPartyId);
    }

    [Fact]
    public void TakeLordPrisoner_LordInAnotherParty_StaysInThatParty()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("PlayerOne");
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var memberHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherPartyId, out var other));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(memberHeroId, out var member));
            // A stale dialog: another party took the hero in before the answer arrived.
            other.MemberRoster.AddToCounts(member.CharacterObject, 1);
            Assert.Same(other, member.PartyBelongedTo);
            Assert.NotSame(member, other.LeaderHero);
        });

        PublishFromClient(playerPartyId, memberHeroId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(memberHeroId, out var member));
            Assert.False(member.IsPrisoner);
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherPartyId, out var other));
            Assert.Same(other, member.PartyBelongedTo);
        });
    }

    private string CreateLord()
    {
        var lordPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string lordHeroId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(lordPartyId, out var lordParty));
            Assert.Same(lordParty, lordParty.LeaderHero.PartyBelongedTo);
            Assert.True(Server.ObjectManager.TryGetId(lordParty.LeaderHero, out lordHeroId));
        });
        return lordHeroId;
    }

    private void PublishFromClient(string playerPartyId, string lordHeroId)
    {
        var client = Clients.First();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(lordHeroId, out var lord));
            client.Resolve<IMessageBroker>().Publish(this, new TakeLordPrisoner(playerParty.Party, lord));
        });
        Server.PumpGameThread();
    }
}
