using E2E.Tests.Util;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation.Tags;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Heroes;

/// <summary>
/// The War Sails at-sea conversation tag on a client, for a prisoner held by no party.
/// </summary>
public class PlayerIsAtSeaTagPatchesTests : SyncTestBase
{
    public PlayerIsAtSeaTagPatchesTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PlayerIsAtSeaTag_PrisonerHeldByNoParty_IsNotApplicable()
    {
        var playerHeroId = CreateLord();
        var lordHeroId = CreateLord();
        var client = Clients.First();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(lordHeroId, out var lord));
            Game.Current.PlayerTroop = playerHero.CharacterObject;
            Assert.NotNull(Hero.MainHero.PartyBelongedTo);
            // A prisoner held by no party, the state battle looting leaves behind (#5125).
            lord._heroState = Hero.CharacterStates.Prisoner;
            Assert.Null(lord.PartyBelongedToAsPrisoner);

            Assert.False(new PlayerIsAtSeaTag().IsApplicableTo(lord.CharacterObject));
        });
    }

    private string CreateLord()
    {
        var lordPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string lordHeroId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(lordPartyId, out var lordParty));
            Assert.NotNull(lordParty.LeaderHero);
            Assert.True(Server.ObjectManager.TryGetId(lordParty.LeaderHero, out lordHeroId));
        });
        return lordHeroId;
    }
}
