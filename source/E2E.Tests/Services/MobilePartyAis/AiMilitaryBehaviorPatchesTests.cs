using Common.Util;
using E2E.Tests.Services.MapEvents;
using Autofac;
using GameInterface.Configuration;
using GameInterface.Services.MobilePartyAIs.Patches;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors.AiBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MobilePartyAis;

/// <summary>
/// Verifies the server AI skips a settlement whose last attacker it is barred from attacking, the co-op
/// version of vanilla's <c>DoNotAttackMainPartyUntil</c> check.
/// </summary>
public class AiMilitaryBehaviorPatchesTests : MapEventTestBase
{
    // The offline protection is on for every test; it never applies to the AI-owned settlements of the others.
    public AiMilitaryBehaviorPatchesTests(ITestOutputHelper output)
        : base(output, builder => builder.RegisterInstance(OfflineProtectionOnConfig()).As<IModConfig>()) { }

    [Theory]
    [InlineData(true, true, false)] // protected, player attacked last: skipped
    [InlineData(false, true, true)] // not protected, player attacked last: suitable
    [InlineData(true, false, true)] // protected, another party attacked last: suitable
    public void Settlement_IsSkippedOnlyWhileProtectedFromItsLastAttacker(bool isProtected, bool playerAttackedLast, bool expectedSuitable)
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("PlayerOne");
        var aiPartyId = CreateServerParty();
        var otherAttackerId = CreateServerParty();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        bool? suitable = null;

        Server.Call(() =>
        {
            var playerParty = Server.GetRegisteredObject<MobileParty>(playerPartyId);
            var aiParty = Server.GetRegisteredObject<MobileParty>(aiPartyId);
            var otherAttacker = Server.GetRegisteredObject<MobileParty>(otherAttackerId);
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            settlement.LastAttackerParty = playerAttackedLast ? playerParty : otherAttacker;

            try
            {
                // The test bootstrap stubs HoursFromNow to Zero, so build the deadline from the current time.
                if (isProtected)
                    DefaultMobilePartyAIModelPatches.PreventAttacksUntil(aiParty, playerParty, Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(12));

                suitable = new AiMilitaryBehavior().CheckIfSettlementIsSuitableForMilitaryAction(
                    settlement, aiParty, Army.ArmyTypes.Besieger, isCalculatingForNewArmyCreation: false);
            }
            finally
            {
                DefaultMobilePartyAIModelPatches.ResetPersistedAttackProtections();
            }
        }, MapEventDisabledMethods);

        Assert.Equal(expectedSuitable, suitable);
    }

    // Wiring only: OfflineSiegeAndRaidProtectionTests covers the rule's other branches.
    [Theory]
    [InlineData(false, false)] // owner offline: no new siege
    [InlineData(true, true)] // owner online: vanilla
    public void OfflinePlayerFief_IsSkippedAsASiegeTarget(bool ownerOnline, bool expectedSuitable)
    {
        const string ownerId = "FiefOwner";
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        RegisterAsPlayerParty(ownerId, heroId, TestEnvironment.CreateRegisteredObject<MobileParty>(), clanId);
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var aiPartyId = CreateServerParty();
        if (ownerOnline) TestEnvironment.ConnectRegisteredPlayer(Clients.First(), ownerId);
        bool? suitable = null;

        Server.Call(() =>
        {
            var hero = Server.GetRegisteredObject<Hero>(heroId);
            var clan = Server.GetRegisteredObject<Clan>(clanId);
            var town = Server.GetRegisteredObject<Town>(townId);
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var aiParty = Server.GetRegisteredObject<MobileParty>(aiPartyId);

            using (new AllowedThread())
            {
                hero.Clan = clan;
                clan.SetLeader(hero);
                settlement.SetSettlementComponent(town);
                town._ownerClan = clan;
            }

            suitable = new AiMilitaryBehavior().CheckIfSettlementIsSuitableForMilitaryAction(
                settlement, aiParty, Army.ArmyTypes.Besieger, isCalculatingForNewArmyCreation: false);
        }, MapEventDisabledMethods);

        Assert.Equal(expectedSuitable, suitable);
    }

    private static IModConfig OfflineProtectionOnConfig()
    {
        var config = new Mock<IModConfig>();
        config.SetupGet(c => c.Data).Returns(new ModConfigData
        {
            ModOptions = new ModOptionsData { BlockAiSiegesAndRaidsForOfflinePlayers = true },
        });
        return config.Object;
    }
}
