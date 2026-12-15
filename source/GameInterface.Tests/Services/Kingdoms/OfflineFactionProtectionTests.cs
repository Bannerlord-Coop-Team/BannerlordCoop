using Common.Util;
using GameInterface.Configuration;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using Moq;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using Xunit;
using CampaignKingdomDecision = TaleWorlds.CampaignSystem.Election.KingdomDecision;

namespace GameInterface.Tests.Services.Kingdoms;

public class OfflineFactionProtectionTests
{
    private readonly Mock<IPlayerManager> playerManager = new();
    private readonly Mock<IObjectManager> objectManager = new();
    private readonly List<Player> players = new();
    private readonly HashSet<Player> connectedPlayers = new();
    private readonly HashSet<Clan> playerClans = new();
    private readonly OfflineFactionProtection protection;
    private ModOptions options;

    private readonly Kingdom aiKingdom;
    private readonly Clan aiClan;
    private readonly Kingdom playerKingdom;
    private readonly Clan playerRulingClan;
    private readonly Player ruler;

    public OfflineFactionProtectionTests()
    {
        SetOption(true);

        playerManager.SetupGet(manager => manager.Players).Returns(players);
        playerManager.Setup(manager => manager.IsConnected(It.IsAny<Player>()))
            .Returns((Player player) => connectedPlayers.Contains(player));
        playerManager.Setup(manager => manager.Contains(It.IsAny<object>()))
            .Returns((object obj) => obj is Clan clan && playerClans.Contains(clan));
        protection = new OfflineFactionProtection(playerManager.Object, objectManager.Object);

        aiKingdom = CreateKingdom(out aiClan);
        playerKingdom = CreateKingdom(out playerRulingClan);
        ruler = AddPlayer("ruler", playerRulingClan, isConnected: false);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void BothOptionsAbsentOrOff_AllowWarOnOfflinePlayerKingdom(bool? option)
    {
        options = new ModOptions(new ModOptionsData
        {
            BlockAiWarDeclarationsOnOfflinePlayers = option,
            BlockAiDiplomacyOnOfflinePlayers = option,
        });

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Theory]
    [InlineData(nameof(DeclareWarDecision))]
    [InlineData(nameof(ProposeCallToWarAgreementDecision))]
    [InlineData(nameof(AcceptCallToWarAgreementDecision))]
    public void AiWarDecision_AgainstOfflinePlayerKingdom_IsRefused(string decisionType)
    {
        CampaignKingdomDecision decision = CreateWarDecision(decisionType, aiClan, playerKingdom);

        Assert.Same(playerKingdom, protection.FindProtectedFaction(decision, options));
    }

    [Fact]
    public void RulerOnline_AllowsWar()
    {
        connectedPlayers.Add(ruler);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Fact]
    public void PlayerVassalOfAiKingdom_CanProposeWarOnOfflinePlayerKingdom()
    {
        Clan vassalClan = CreateClan(aiKingdom);
        AddPlayer("vassal", vassalClan, isConnected: true);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(vassalClan, playerKingdom), options));
    }

    [Fact]
    public void AcceptCallToWar_ProposedByOnlinePlayerKingdom_IsAllowed()
    {
        // CoopKingdomElection authors this for the called player kingdom's ruling clan.
        CreateKingdom(out Clan calledRulingClan);
        AddPlayer("called", calledRulingClan, isConnected: true);
        var decision = AcceptCallToWar(calledRulingClan, aiKingdom, playerKingdom);

        Assert.Null(protection.FindProtectedFaction(decision, options));
    }

    [Fact]
    public void AiKingdomTarget_IsAllowed()
    {
        Kingdom otherAiKingdom = CreateKingdom(out _);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, otherAiKingdom), options));
    }

    [Fact]
    public void OfflinePlayerServingInAiKingdom_IsNotProtected()
    {
        Kingdom otherAiKingdom = CreateKingdom(out _);
        AddPlayer("servant", CreateClan(otherAiKingdom), isConnected: false);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, otherAiKingdom), options));
    }

    [Fact]
    public void RulerOffline_PlayerVassalOnline_AllowsWar()
    {
        AddPlayer("vassal", CreateClan(playerKingdom), isConnected: true);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Fact]
    public void RulerOffline_PlayerMercenaryOnline_KeepsProtection()
    {
        // A mercenary has no vote on the kingdom's war or peace.
        Clan mercenaryClan = CreateClan(playerKingdom);
        mercenaryClan.IsUnderMercenaryService = true;
        AddPlayer("mercenary", mercenaryClan, isConnected: true);

        Assert.NotNull(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Fact]
    public void OnlinePlayerOfAnotherFaction_DoesNotProtectTarget()
    {
        AddPlayer("elsewhere", CreateClan(aiKingdom), isConnected: true);

        Assert.NotNull(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void IndependentPlayerClan_IsProtectedOnlyWhileOffline(bool isConnected, bool expectedRefused)
    {
        Clan independentClan = CreateClan();
        AddPlayer("independent", independentClan, isConnected);

        IFaction expected = expectedRefused ? independentClan : null;
        Assert.Same(expected, protection.FindProtectedFaction(DeclareWar(aiClan, independentClan), options));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void CoopClan_IsProtectedOnlyWhileAllMembersAreOffline(bool rulerOnline, bool memberOnline, bool expectedRefused)
    {
        if (rulerOnline) connectedPlayers.Add(ruler);
        AddPlayer("member", playerRulingClan, memberOnline);

        IFaction protectedFaction = protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options);
        Assert.Equal(expectedRefused, protectedFaction != null);
    }

    [Fact]
    public void CoopClanMember_WithStaleRegisteredClan_CountsFromHeroClan()
    {
        // The member joined the ruling clan this session, so Player.ClanId still names the old clan.
        AddPlayer("member", playerRulingClan, isConnected: true, registeredClan: CreateClan());

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Fact]
    public void ConnectedPlayer_WithoutResolvableHero_CountsFromRegisteredClan()
    {
        var player = new Player("nohero", "missing_hero", "nohero_party", "nohero_clan", "nohero_character");
        Clan registeredClan = CreateClan(playerKingdom);
        objectManager.Setup(manager => manager.TryGetObject("nohero_clan", out registeredClan)).Returns(true);
        players.Add(player);
        connectedPlayers.Add(player);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Fact]
    public void ConnectedPlayer_WithHeroOutsideAnyClan_CountsFromRegisteredClan()
    {
        AddPlayer("clanless", heroClan: null, isConnected: true, registeredClan: CreateClan(playerKingdom));

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, playerKingdom), options));
    }

    [Fact]
    public void PlayerClanInsideAKingdom_AsTarget_IsNotProtectedOnItsOwn()
    {
        // Only a kingdom or an independent clan is a war target the rule protects.
        Clan vassalClan = CreateClan(aiKingdom);
        AddPlayer("vassal", vassalClan, isConnected: false);

        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, vassalClan), options));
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

        Assert.Null(protection.FindProtectedFaction(decision, options));
    }

    [Fact]
    public void OddData_FailsOpenWithoutThrowing()
    {
        Kingdom noRulerKingdom = CreateKingdom(out _);
        noRulerKingdom._rulingClan = null;
        Kingdom eliminatedKingdom = CreateKingdom(out Clan eliminatedRulingClan);
        AddPlayer("eliminated", eliminatedRulingClan, isConnected: false);
        eliminatedKingdom._isEliminated = true;
        var noProposer = DeclareWar(null!, playerKingdom);

        Assert.Null(protection.FindProtectedFaction(null!, options));
        Assert.Null(protection.FindProtectedFaction(noProposer, options));
        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, null!), options));
        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, noRulerKingdom), options));
        Assert.Null(protection.FindProtectedFaction(DeclareWar(aiClan, eliminatedKingdom), options));
    }

    [Fact]
    public void WarOption_CallToWarThatCallsInOfflinePlayerKingdom_IsRefused()
    {
        Kingdom enemyKingdom = CreateKingdom(out _);

        Assert.Same(playerKingdom, protection.FindProtectedFaction(ProposeCallToWar(aiClan, enemyKingdom, calledKingdom: playerKingdom), options));
    }

    [Fact]
    public void WarOption_OfferRedirectedToOfflinePlayerKingdom_IsRefused()
    {
        // CoopKingdomElection proposes the call-to-war offer in the name of the called kingdom's ruling clan.
        Kingdom enemyKingdom = CreateKingdom(out _);

        Assert.Same(playerKingdom, protection.FindProtectedFaction(AcceptCallToWar(playerRulingClan, aiKingdom, enemyKingdom), options));
    }

    [Fact]
    public void OfflinePlayerProposer_IsTreatedLikeAnAiProposer()
    {
        // Only the server proposes for an offline player clan, so it is not the player's own decision.
        Clan offlineVassal = CreateClan(aiKingdom);
        AddPlayer("offlineVassal", offlineVassal, isConnected: false);

        Assert.NotNull(protection.FindProtectedFaction(DeclareWar(offlineVassal, playerKingdom), options));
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

        Assert.Same(playerKingdom, protection.FindProtectedFaction(CreateDecision(decisionType, aiClan, factionField, playerKingdom), options));
    }

    [Theory]
    [InlineData(typeof(DeclareWarDecision), false)]
    [InlineData(typeof(MakePeaceKingdomDecision), false)]
    [InlineData(typeof(StartAllianceDecision), false)]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), false)]
    [InlineData(typeof(AcceptCallToWarAgreementDecision), false)]
    [InlineData(typeof(TradeAgreementDecision), false)]
    [InlineData(typeof(StartAllianceDecision), true)]
    [InlineData(typeof(MakePeaceKingdomDecision), true)]
    public void DiplomacyOption_DecisionInsideOfflinePlayerKingdom_IsRefused(Type decisionType, bool proposedByOfflineRuler)
    {
        // An AI vassal's proposal, or an AI offer the server redirected to the offline ruler.
        SetOptions(blockWars: false, blockDiplomacy: true);
        var decision = (CampaignKingdomDecision)ObjectHelper.SkipConstructor(decisionType);
        if (proposedByOfflineRuler)
        {
            decision.ProposerClan = playerRulingClan;
        }
        else
        {
            decision.ProposerClan = CreateClan(playerKingdom);
        }

        Assert.Same(playerKingdom, protection.FindProtectedFaction(decision, options));
    }

    [Theory]
    [InlineData(typeof(DeclareWarDecision), nameof(DeclareWarDecision.FactionToDeclareWarOn))]
    [InlineData(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.CalledKingdom))]
    [InlineData(typeof(StartAllianceDecision), nameof(StartAllianceDecision.KingdomToStartAllianceWith))]
    public void WarOptionOnly_AiVassalDecisionInsideOfflinePlayerKingdom_IsAllowed(Type decisionType, string factionField)
    {
        // The deciding kingdom is protected only by the diplomacy option.
        Clan aiVassal = CreateClan(playerKingdom);

        Assert.Null(protection.FindProtectedFaction(CreateDecision(decisionType, aiVassal, factionField, aiKingdom), options));
    }

    [Fact]
    public void DiplomacyOption_AiDecisionBetweenAiKingdoms_IsAllowed()
    {
        SetOptions(blockWars: false, blockDiplomacy: true);
        Kingdom otherAiKingdom = CreateKingdom(out _);

        Assert.Null(protection.FindProtectedFaction(
            CreateDecision(typeof(StartAllianceDecision), aiClan, nameof(StartAllianceDecision.KingdomToStartAllianceWith), otherAiKingdom),
            options));
    }

    [Fact]
    public void DiplomacyOption_NonDiplomacyDecisionInsideOfflinePlayerKingdom_IsAllowed()
    {
        SetOptions(blockWars: false, blockDiplomacy: true);
        var decision = ObjectHelper.SkipConstructor<KingdomPolicyDecision>();
        decision.ProposerClan = CreateClan(playerKingdom);

        Assert.Null(protection.FindProtectedFaction(decision, options));
    }

    private void SetOption(bool enabled) => SetOptions(blockWars: enabled, blockDiplomacy: false);

    private void SetOptions(bool blockWars, bool blockDiplomacy)
    {
        options = new ModOptions(new ModOptionsData
        {
            BlockAiWarDeclarationsOnOfflinePlayers = blockWars,
            BlockAiDiplomacyOnOfflinePlayers = blockDiplomacy,
        });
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

    private Player AddPlayer(string controllerId, Clan? heroClan, bool isConnected, Clan? registeredClan = null)
    {
        var hero = ObjectHelper.SkipConstructor<Hero>();
        hero._clan = heroClan;
        Clan storedClan = (registeredClan ?? heroClan)!;
        var player = new Player(controllerId, controllerId + "_hero", controllerId + "_party", controllerId + "_clan", controllerId + "_character");

        objectManager.Setup(manager => manager.TryGetObject(player.HeroId, out hero)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(player.ClanId, out storedClan)).Returns(true);
        players.Add(player);
        playerClans.Add(heroClan ?? storedClan);
        if (isConnected) connectedPlayers.Add(player);
        return player;
    }

    private static CampaignKingdomDecision CreateWarDecision(string decisionType, Clan proposer, Kingdom target) => decisionType switch
    {
        nameof(DeclareWarDecision) => DeclareWar(proposer, target),
        nameof(ProposeCallToWarAgreementDecision) => ProposeCallToWar(proposer, target),
        nameof(AcceptCallToWarAgreementDecision) => AcceptCallToWar(proposer, null!, target),
        _ => throw new ArgumentOutOfRangeException(nameof(decisionType)),
    };

    private static DeclareWarDecision DeclareWar(Clan proposer, IFaction target)
    {
        var decision = ObjectHelper.SkipConstructor<DeclareWarDecision>();
        decision.ProposerClan = proposer;
        AccessTools.Field(typeof(DeclareWarDecision), nameof(DeclareWarDecision.FactionToDeclareWarOn)).SetValue(decision, target);
        return decision;
    }

    private static ProposeCallToWarAgreementDecision ProposeCallToWar(Clan proposer, Kingdom target, Kingdom? calledKingdom = null)
    {
        var decision = ObjectHelper.SkipConstructor<ProposeCallToWarAgreementDecision>();
        decision.ProposerClan = proposer;
        AccessTools.Field(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.KingdomToCallToWarAgainst))
            .SetValue(decision, target);
        AccessTools.Field(typeof(ProposeCallToWarAgreementDecision), nameof(ProposeCallToWarAgreementDecision.CalledKingdom))
            .SetValue(decision, calledKingdom);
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
