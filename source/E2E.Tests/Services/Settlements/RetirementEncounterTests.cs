using Common.Util;
using E2E.Tests.Util;
using GameInterface.Services.Settlements.Interfaces;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Settlements;

/// <summary>Conversation setup after the client receives entry to the retirement retreat.</summary>
public class RetirementEncounterTests : SyncTestBase
{
    public RetirementEncounterTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PartyAlreadyInsideRetreat_HermitConversationGetsNormalFaceIdle()
    {
        var client = Clients.First();
        CreatePlayer(client, "player");
        using var menus = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu)));

        client.Call(() =>
        {
            Settlement retreat;
            CharacterObject hermit;
            using (new AllowedThread())
            {
                retreat = new Settlement { StringId = "retirement_retreat" };
                retreat.SetSettlementComponent(new RetirementSettlementComponent());
                hermit = new CharacterObject { StringId = "sp_hermit", _occupation = Occupation.Special };

                // CurrentSettlement replicates before the server approves the encounter.
                MobileParty.MainParty._currentSettlement = retreat;
                client.Resolve<ISettlementInterface>().StartSettlementEncounter(MobileParty.MainParty, retreat);
            }

            Assert.Equal("retirement_place", Assert.Single(menus.MenusFor(client)));
            Assert.Same(retreat.Party, PlayerEncounter.EncounteredParty);
            Assert.Equal("convo_normal", CharacterHelper.GetDefaultFaceIdle(hermit));
            Assert.Equal(BattleSideEnum.Defender, PlayerEncounter.Current.OpponentSide);
        });
    }
}
