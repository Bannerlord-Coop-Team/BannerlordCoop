using Common.Util;
using E2E.Tests.Environment.Instance;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// #5392: a player whose enemies are all wounded gets "Capture the enemy." in the encounter menu. The server
/// leaves a battle with a connected player to that player, so the click must end it as a win for their side.
/// </summary>
public class CaptureEnemyOptionTests : MapEventTestBase
{
    private const string CaptureOption = "capture_the_enemy";

    public CaptureEnemyOptionTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    public void SideLeaderClick_EndsBattleAsWin(BattleSideEnum playerSide)
    {
        var context = CreateServerMapEvent();
        var (playerPartyId, enemyPartyId) = playerSide == BattleSideEnum.Attacker
            ? (context.AttackerPartyId, context.DefenderPartyId)
            : (context.DefenderPartyId, context.AttackerPartyId);
        WoundWholeParty(enemyPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", playerPartyId, context.MapEventId);

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, playerPartyId, enemyPartyId);
    }

    [Fact]
    public void JoinerClick_EndsBattleAsWin()
    {
        var context = CreateServerMapEvent();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        WoundWholeParty(context.DefenderPartyId);
        SeatPlayer(Clients.First(), "1", context.AttackerPartyId, context.MapEventId);
        var joiner = Clients.Last();
        SeatPlayer(joiner, "2", joinerPartyId, context.MapEventId);

        ClickCapture(joiner);

        AssertWonEverywhere(context.MapEventId, joinerPartyId, context.DefenderPartyId);
    }

    /// <summary>Makes the party a connected player's, with that client standing in the battle's encounter menu.</summary>
    private void SeatPlayer(EnvironmentInstance client, string controllerId, string partyId, string mapEventId)
    {
        RegisterAsPlayerParty(controllerId, TestEnvironment.CreateRegisteredObject<Hero>(), partyId);
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);
        SetMockPlayerEncounter(client, mapEventId: mapEventId);
        EnableHeadlessEncounterFinish(client);
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            AddVanillaMenu(new EncounterGameMenuBehavior(), "encounter", (CaptureOption, "Capture the enemy.", false));
        }, MapEventDisabledMethods);
    }

    /// <summary>Leaves only wounded regulars in the party on every instance, as a finished fight does.</summary>
    private void WoundWholeParty(string partyId)
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(partyId).Party;
                using (new AllowedThread())
                {
                    party.MemberRoster.Clear();
                    party.MemberRoster.AddToCounts(instance.GetRegisteredObject<CharacterObject>(troopId), 5, woundedCount: 5);
                }

                Assert.Equal(5, party.MemberRoster.TotalManCount);
                Assert.Equal(0, party.NumberOfHealthyMembers);
            }, MapEventDisabledMethods);
        }
    }

    /// <summary>Clicks vanilla's own option, which must be on offer first.</summary>
    private void ClickCapture(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            var option = Campaign.Current.GameMenuManager.GetGameMenu("encounter").MenuOptions
                .Single(o => o.IdString == CaptureOption);
            var args = new MenuCallbackArgs((MenuContext)null!, option.Text);
            Assert.True(option.OnCondition(args));
            Assert.True(args.IsEnabled);

            option.OnConsequence(args);
        }, MapEventDisabledMethods);
    }

    private void AssertWonEverywhere(string mapEventId, string winnerPartyId, string enemyPartyId)
    {
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _), "the battle should be over");
                Assert.Null(instance.GetRegisteredObject<MobileParty>(winnerPartyId).Party.MapEventSide);
                // Only a win destroys the wounded enemy; a battle that is merely left keeps the party.
                Assert.False(instance.ObjectManager.TryGetObject<MobileParty>(enemyPartyId, out _), "the enemy should be captured");
            }, MapEventDisabledMethods);
        }
    }
}
