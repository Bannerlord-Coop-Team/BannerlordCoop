using Common.Util;
using GameInterface.Configuration;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.Players;
using HarmonyLib;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using Xunit;
using CampaignKingdomDecision = TaleWorlds.CampaignSystem.Election.KingdomDecision;

namespace GameInterface.Tests.Services.Kingdoms;

public class OfflineFactionProtectionTests
{
    private readonly Mock<IPlayerManager> playerManager = new();
    private readonly ModConfigData config = new() { ModOptions = new ModOptionsData() };
    private readonly HashSet<Clan> playerClans = new();
    private readonly List<Clan> connectedPlayerClans = new();
    private readonly OfflineFactionProtection protection;

    private readonly Kingdom aiKingdom;
    private readonly Clan aiClan;
    private readonly Kingdom playerKingdom;
    private readonly Clan playerRulingClan;

    public OfflineFactionProtectionTests()
    {
        SetWarOptionOnly(true);

        playerManager.Setup(manager => manager.Contains(It.IsAny<object>()))
            .Returns((object obj) => obj is Clan clan && playerClans.Contains(clan));
        playerManager.Setup(manager => manager.HasConnectedPlayer(It.IsAny<Func<Clan, bool>>()))
            .Returns((Func<Clan, bool> clanMatches) => connectedPlayerClans.Any(clanMatches));
        var modConfig = new Mock<IModConfig>();
        modConfig.SetupGet(c => c.Data).Returns(config);
        protection = new OfflineFactionProtection(playerManager.Object, modConfig.Object);

        aiKingdom = CreateKingdom(out aiClan);
        playerKingdom = CreateKingdom(out playerRulingClan);
        AddPlayer(playerRulingClan, isConnected: false);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void BothOptionsAbsentOrOff_AllowWarOnOfflinePlayerKingdom(bool? option)
    {
        SetOptions(blockWars: option, blockDiplomacy: option);

        Assert.Null(Find(DeclareWar(aiClan, playerKingdom)));
    }

    [Theory]
    [InlineData(typeof(DeclareWarDecision), nameof(DeclareWarDecision.FactionToDeclareWarOn))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.KingdomToCallToWarAgainst))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.CalledKingdom))]
    [InlineData(typeof(AcceptCallToWarAgreementDecision), nameof(AcceptCallToWarAgreementDecision.KingdomToCallToWarAgainst))]
    public void AiWarDecision_PullingOfflinePlayerKingdomIntoWar_IsRefused(Type decisionType, string factionField)
    {
        CampaignKingdomDecision decision = CreateDecision(decisionType, aiClan, factionField, playerKingdom);

        Assert.Same(playerKingdom, Find(decision));
    }

    [Fact]
    public void RulerOnline_AllowsWar()
    {
        connectedPlayerClans.Add(playerRulingClan);

        Assert.Null(Find(DeclareWar(aiClan, playerKingdom)));
    }

    [Fact]
    public void PlayerVassalOfAiKingdom_CanProposeWarOnOfflinePlayerKingdom()
    {
        Clan vassalClan = CreateClan(aiKingdom);
        AddPlayer(vassalClan, isConnected: true);

        Assert.Null(Find(DeclareWar(vassalClan, playerKingdom)));
    }

    [Fact]
    public void AiKingdomTarget_IsAllowed()
    {
        Kingdom otherAiKingdom = CreateKingdom(out _);

        Assert.Null(Find(DeclareWar(aiClan, otherAiKingdom)));
    }

    [Fact]
    public void OfflinePlayerServingInAiKingdom_IsNotProtected()
    {
        Kingdom otherAiKingdom = CreateKingdom(out _);
        AddPlayer(CreateClan(otherAiKingdom), isConnected: false);

        Assert.Null(Find(DeclareWar(aiClan, otherAiKingdom)));
    }

    [Fact]
    public void RulerOffline_PlayerVassalOnline_AllowsWar()
    {
        AddPlayer(CreateClan(playerKingdom), isConnected: true);

        Assert.Null(Find(DeclareWar(aiClan, playerKingdom)));
    }

    [Fact]
    public void RulerOffline_PlayerMercenaryOnline_KeepsProtection()
    {
        // A mercenary has no vote on the kingdom's war or peace.
        Clan mercenaryClan = CreateClan(playerKingdom);
        mercenaryClan.IsUnderMercenaryService = true;
        AddPlayer(mercenaryClan, isConnected: true);

        Assert.Same(playerKingdom, Find(DeclareWar(aiClan, playerKingdom)));
    }

    [Fact]
    public void OnlinePlayerOfAnotherFaction_DoesNotProtectTarget()
    {
        AddPlayer(CreateClan(aiKingdom), isConnected: true);

        Assert.Same(playerKingdom, Find(DeclareWar(aiClan, playerKingdom)));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void IndependentPlayerClan_IsProtectedOnlyWhileOffline(bool isConnected, bool expectedRefused)
    {
        Clan independentClan = CreateClan();
        AddPlayer(independentClan, isConnected);

        IFaction expected = expectedRefused ? independentClan : null;
        Assert.Same(expected, Find(DeclareWar(aiClan, independentClan)));
    }

    [Fact]
    public void PlayerClanInsideAKingdom_AsTarget_IsNotProtectedOnItsOwn()
    {
        // Only a kingdom or an independent clan is a war target the rule protects.
        Clan vassalClan = CreateClan(aiKingdom);
        AddPlayer(vassalClan, isConnected: false);

        Assert.Null(Find(DeclareWar(aiClan, vassalClan)));
    }

    [Theory]
    [InlineData(typeof(MakePeaceKingdomDecision), nameof(MakePeaceKingdomDecision.FactionToMakePeaceWith))]
    [InlineData(typeof(StartAllianceDecision), nameof(StartAllianceDecision.KingdomToStartAllianceWith))]
    [InlineData(typeof(TradeAgreementDecision), nameof(TradeAgreementDecision.TargetKingdom))]
    [InlineData(typeof(KingdomPolicyDecision), null)]
    public void WarOptionOnly_NonWarDecisionsWithOfflinePlayerKingdom_AreAllowed(Type decisionType, string? targetField)
    {
        var decision = (CampaignKingdomDecision)ObjectHelper.SkipConstructor(decisionType);
        decision.ProposerClan = aiClan;
        if (targetField != null) AccessTools.Field(decisionType, targetField).SetValue(decision, playerKingdom);

        Assert.Null(Find(decision));
    }

    [Fact]
    public void OddData_FailsOpenWithoutThrowing()
    {
        Kingdom noRulerKingdom = CreateKingdom(out _);
        noRulerKingdom._rulingClan = null;
        Kingdom eliminatedKingdom = CreateKingdom(out Clan eliminatedRulingClan);
        AddPlayer(eliminatedRulingClan, isConnected: false);
        eliminatedKingdom._isEliminated = true;

        Assert.Null(Find(DeclareWar(aiClan, null!)));
        Assert.Null(Find(DeclareWar(aiClan, noRulerKingdom)));
        Assert.Null(Find(DeclareWar(aiClan, eliminatedKingdom)));
    }

    [Fact]
    public void WarOption_CallToWarOfferRedirectedToOfflinePlayerKingdom_IsRefused()
    {
        // The offer is proposed by the called kingdom's ruling clan, but the AI clan made the original call.
        Kingdom enemyKingdom = CreateKingdom(out _);
        var offer = AcceptCallToWar(playerRulingClan, callingKingdom: aiKingdom, target: enemyKingdom);

        Assert.Same(playerKingdom, protection.FindProtectedFaction(offer, aiClan));
    }

    [Fact]
    public void DiplomacyOption_OfferRedirectedFromConnectedPlayer_IsAllowed()
    {
        // A connected player's peace offer to an offline ruler, proposed by that ruler's clan.
        SetOptions(blockWars: false, blockDiplomacy: true);
        Clan connectedPlayerClan = CreateClan(aiKingdom);
        AddPlayer(connectedPlayerClan, isConnected: true);
        var offer = CreateDecision(typeof(MakePeaceKingdomDecision), playerRulingClan, nameof(MakePeaceKingdomDecision.FactionToMakePeaceWith), aiKingdom);

        Assert.Null(protection.FindProtectedFaction(offer, connectedPlayerClan));
    }

    [Fact]
    public void OfflinePlayerProposer_IsTreatedLikeAnAiProposer()
    {
        // Only the server proposes for an offline player clan, so it is not the player's own decision.
        Clan offlineVassal = CreateClan(aiKingdom);
        AddPlayer(offlineVassal, isConnected: false);

        Assert.Same(playerKingdom, Find(DeclareWar(offlineVassal, playerKingdom)));
    }

    [Theory]
    [InlineData(typeof(DeclareWarDecision), nameof(DeclareWarDecision.FactionToDeclareWarOn))]
    [InlineData(typeof(MakePeaceKingdomDecision), nameof(MakePeaceKingdomDecision.FactionToMakePeaceWith))]
    [InlineData(typeof(StartAllianceDecision), nameof(StartAllianceDecision.KingdomToStartAllianceWith))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.CalledKingdom))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.KingdomToCallToWarAgainst))]
    [InlineData(typeof(AcceptCallToWarAgreementDecision), nameof(AcceptCallToWarAgreementDecision.CallingKingdom))]
    [InlineData(typeof(AcceptCallToWarAgreementDecision), nameof(AcceptCallToWarAgreementDecision.KingdomToCallToWarAgainst))]
    [InlineData(typeof(TradeAgreementDecision), nameof(TradeAgreementDecision.TargetKingdom))]
    public void DiplomacyOption_AiDecisionWithOfflinePlayerKingdom_IsRefused(Type decisionType, string factionField)
    {
        SetOptions(blockWars: false, blockDiplomacy: true);

        Assert.Same(playerKingdom, Find(CreateDecision(decisionType, aiClan, factionField, playerKingdom)));
    }

    [Theory]
    [InlineData(typeof(DeclareWarDecision))]
    [InlineData(typeof(MakePeaceKingdomDecision))]
    [InlineData(typeof(StartAllianceDecision))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision))]
    [InlineData(typeof(AcceptCallToWarAgreementDecision))]
    [InlineData(typeof(TradeAgreementDecision))]
    public void DiplomacyOption_AiVassalDecisionInsideOfflinePlayerKingdom_IsRefused(Type decisionType)
    {
        SetOptions(blockWars: false, blockDiplomacy: true);
        var decision = (CampaignKingdomDecision)ObjectHelper.SkipConstructor(decisionType);
        decision.ProposerClan = CreateClan(playerKingdom);

        Assert.Same(playerKingdom, Find(decision));
    }

    [Theory]
    [InlineData(typeof(DeclareWarDecision), nameof(DeclareWarDecision.FactionToDeclareWarOn))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.CalledKingdom))]
    [InlineData(typeof(StartAllianceDecision), nameof(StartAllianceDecision.KingdomToStartAllianceWith))]
    public void WarOptionOnly_AiVassalDecisionInsideOfflinePlayerKingdom_IsAllowed(Type decisionType, string factionField)
    {
        // The deciding kingdom is protected only by the diplomacy option.
        Clan aiVassal = CreateClan(playerKingdom);

        Assert.Null(Find(CreateDecision(decisionType, aiVassal, factionField, aiKingdom)));
    }

    [Fact]
    public void DiplomacyOption_AiDecisionBetweenAiKingdoms_IsAllowed()
    {
        SetOptions(blockWars: false, blockDiplomacy: true);
        Kingdom otherAiKingdom = CreateKingdom(out _);

        Assert.Null(Find(CreateDecision(typeof(StartAllianceDecision), aiClan, nameof(StartAllianceDecision.KingdomToStartAllianceWith), otherAiKingdom)));
    }

    [Fact]
    public void DiplomacyOption_NonDiplomacyDecisionInsideOfflinePlayerKingdom_IsAllowed()
    {
        SetOptions(blockWars: false, blockDiplomacy: true);
        var decision = ObjectHelper.SkipConstructor<KingdomPolicyDecision>();
        decision.ProposerClan = CreateClan(playerKingdom);

        Assert.Null(Find(decision));
    }

    private IFaction Find(CampaignKingdomDecision decision) => protection.FindProtectedFaction(decision, decision.ProposerClan);

    private void SetWarOptionOnly(bool enabled) => SetOptions(blockWars: enabled, blockDiplomacy: false);

    private void SetOptions(bool? blockWars, bool? blockDiplomacy)
    {
        config.ModOptions.BlockAiWarDeclarationsOnOfflinePlayers = blockWars;
        config.ModOptions.BlockAiDiplomacyOnOfflinePlayers = blockDiplomacy;
    }

    private static CampaignKingdomDecision CreateDecision(Type decisionType, Clan proposer, string factionField, IFaction faction)
    {
        var decision = (CampaignKingdomDecision)ObjectHelper.SkipConstructor(decisionType);
        decision.ProposerClan = proposer;
        AccessTools.Field(decisionType, factionField).SetValue(decision, faction);
        return decision;
    }

    private static Kingdom CreateKingdom(out Clan rulingClan)
    {
        var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
        rulingClan = CreateClan(kingdom);
        kingdom._rulingClan = rulingClan;
        return kingdom;
    }

    private static Clan CreateClan(Kingdom? kingdom = null)
    {
        var clan = ObjectHelper.SkipConstructor<Clan>();
        clan._kingdom = kingdom;
        return clan;
    }

    private void AddPlayer(Clan clan, bool isConnected)
    {
        playerClans.Add(clan);
        if (isConnected) connectedPlayerClans.Add(clan);
    }

    private static DeclareWarDecision DeclareWar(Clan proposer, IFaction target)
    {
        var decision = ObjectHelper.SkipConstructor<DeclareWarDecision>();
        decision.ProposerClan = proposer;
        AccessTools.Field(typeof(DeclareWarDecision), nameof(DeclareWarDecision.FactionToDeclareWarOn)).SetValue(decision, target);
        return decision;
    }

    private static AcceptCallToWarAgreementDecision AcceptCallToWar(Clan proposer, Kingdom callingKingdom, Kingdom target)
    {
        var decision = ObjectHelper.SkipConstructor<AcceptCallToWarAgreementDecision>();
        decision.ProposerClan = proposer;
        AccessTools.Field(typeof(AcceptCallToWarAgreementDecision), nameof(AcceptCallToWarAgreementDecision.CallingKingdom))
            .SetValue(decision, callingKingdom);
        AccessTools.Field(typeof(AcceptCallToWarAgreementDecision), nameof(AcceptCallToWarAgreementDecision.KingdomToCallToWarAgainst))
            .SetValue(decision, target);
        return decision;
    }
}
