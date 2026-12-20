using Autofac;
using Common;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Configuration;
using GameInterface.Policies;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.Kingdoms.Messages;
using Moq;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.Library;
using Xunit;
using CampaignKingdomDecision = TaleWorlds.CampaignSystem.Election.KingdomDecision;

namespace GameInterface.Tests.Services.Kingdoms;

[Collection(ModInformationRoleCollection.Name)]
public class KingdomInterfaceTests : IDisposable
{
    private readonly bool wasServer = ModInformation.IsServer;
    private readonly ILifetimeScope previousContainer;
    private readonly Mock<IKingdomDecisionVoteManager> voteManager = new();
    private readonly Mock<IOfflineFactionProtection> offlineFactionProtection = new();
    private readonly Mock<IKingdomDecisionDataConverter> decisionDataConverter = new();
    private readonly RedirectedOfferProposerScope proposerScope = new();
    private readonly List<DecisionAdded> published = new();
    private readonly Action<MessagePayload<DecisionAdded>> capture;
    private readonly KingdomInterface kingdomInterface;
    private IContainer? container;

    public KingdomInterfaceTests()
    {
        ContainerProvider.TryGetContainer(out previousContainer);
        ModInformation.IsServer = true;
        capture = payload => published.Add(payload.What);
        MessageBroker.Instance.Subscribe(capture);
        kingdomInterface = new KingdomInterface(voteManager.Object, offlineFactionProtection.Object, decisionDataConverter.Object, proposerScope);
    }

    public void Dispose()
    {
        MessageBroker.Instance.Unsubscribe(capture);
        ModInformation.IsServer = wasServer;
        if (previousContainer != null) ContainerProvider.SetContainer(previousContainer);
        else ContainerProvider.Clear();
        container?.Dispose();
    }

    [Fact]
    public void AddDecisionPrefix_RefusedDecision_SpendsNoInfluenceAndIsNotQueuedOrSynced()
    {
        UseSyncPolicy(allowOriginal: false);
        var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
        kingdom._unresolvedDecisions = new MBList<CampaignKingdomDecision>();
        var proposerClan = ObjectHelper.SkipConstructor<Clan>();
        proposerClan._influence = 500f;
        var decision = ObjectHelper.SkipConstructor<DeclareWarDecision>();
        decision.ProposerClan = proposerClan;
        IFaction target = ObjectHelper.SkipConstructor<Kingdom>();
        offlineFactionProtection.Setup(protection => protection.FindProtectedFaction(decision, proposerClan, It.IsAny<ModOptions>())).Returns(target);

        bool runOriginal = kingdomInterface.AddDecisionPrefix(kingdom, decision, ignoreInfluenceCost: false);

        Assert.False(runOriginal);
        Assert.Empty(published);
        Assert.Empty(kingdom._unresolvedDecisions);
        Assert.Equal(500f, proposerClan._influence);
        voteManager.VerifyNoOtherCalls();
    }

    // A redirected offer's ProposerClan is the target kingdom's ruler, so the gate must judge it by who made it.
    [Fact]
    public void AddDecisionPrefix_RedirectedOffer_IsJudgedByItsOriginalProposer()
    {
        UseSyncPolicy(allowOriginal: false);
        var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
        kingdom._unresolvedDecisions = new MBList<CampaignKingdomDecision>();
        var offer = ObjectHelper.SkipConstructor<MakePeaceKingdomDecision>();
        offer.ProposerClan = ObjectHelper.SkipConstructor<Clan>();
        var originalProposer = ObjectHelper.SkipConstructor<Clan>();
        offlineFactionProtection.Setup(protection => protection.FindProtectedFaction(offer, It.IsAny<Clan>(), It.IsAny<ModOptions>()))
            .Returns(ObjectHelper.SkipConstructor<Kingdom>());

        using (proposerScope.Enter(offer, originalProposer))
        {
            kingdomInterface.AddDecisionPrefix(kingdom, offer, ignoreInfluenceCost: true);
        }

        offlineFactionProtection.Verify(protection => protection.FindProtectedFaction(offer, originalProposer, It.IsAny<ModOptions>()), Times.Once);
        offlineFactionProtection.Verify(protection => protection.FindProtectedFaction(offer, offer.ProposerClan, It.IsAny<ModOptions>()), Times.Never);
    }

    [Fact]
    public void AddDecisionPrefix_ClientProposesUnsupportedType_KeepsItOutOfTheLocalList()
    {
        ModInformation.IsServer = false;
        UseSyncPolicy(allowOriginal: false);
        var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
        kingdom._unresolvedDecisions = new MBList<CampaignKingdomDecision>();
        var decision = ObjectHelper.SkipConstructor<TestModKingdomDecision>();
        decisionDataConverter.Setup(converter => converter.IsSupported(decision)).Returns(false);
        var shown = new List<string>();
        Action<MessagePayload<ShowLocalizedInformation>> showCapture = payload => shown.Add(payload.What.Text.ToString());
        MessageBroker.Instance.Subscribe(showCapture);

        bool runOriginal;
        try
        {
            runOriginal = kingdomInterface.AddDecisionPrefix(kingdom, decision, ignoreInfluenceCost: false);
        }
        finally
        {
            MessageBroker.Instance.Unsubscribe(showCapture);
        }

        Assert.False(runOriginal);
        Assert.Empty(published);
        Assert.Empty(kingdom._unresolvedDecisions);
        Assert.Single(shown, text => text.Contains("kingdom decision can't be proposed"));
        voteManager.VerifyNoOtherCalls();
    }

    [Fact]
    public void AddDecisionPrefix_AllowedOriginalScope_SkipsTheOfflineFactionGate()
    {
        UseSyncPolicy(allowOriginal: true);
        var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
        var decision = ObjectHelper.SkipConstructor<DeclareWarDecision>();

        bool runOriginal = kingdomInterface.AddDecisionPrefix(kingdom, decision, ignoreInfluenceCost: false);

        Assert.True(runOriginal);
        offlineFactionProtection.Verify(protection => protection.FindProtectedFaction(It.IsAny<CampaignKingdomDecision>(), It.IsAny<Clan>(), It.IsAny<ModOptions>()), Times.Never);
    }

    [Fact]
    public void RemoveDecisionPrefix_ClientAllowedScope_LeavesTheRemovalToTheServer()
    {
        ModInformation.IsServer = false;
        UseSyncPolicy(allowOriginal: true);
        var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
        var claimant = ObjectHelper.SkipConstructor<SettlementClaimantDecision>();
        var peace = ObjectHelper.SkipConstructor<MakePeaceKingdomDecision>();
        kingdom._unresolvedDecisions = new MBList<CampaignKingdomDecision> { claimant, peace };

        using (new AllowedThread())
        {
            Assert.False(kingdomInterface.RemoveDecisionPrefix(kingdom, claimant));
        }

        // The server's remove of index 0 still lands on the claimant instead of the peace decision after it.
        kingdomInterface.RemoveDecision(kingdom, kingdom._unresolvedDecisions[0]);
        Assert.Same(peace, Assert.Single(kingdom._unresolvedDecisions));
    }

    private void UseSyncPolicy(bool allowOriginal)
    {
        var builder = new ContainerBuilder();
        builder.RegisterInstance(Mock.Of<ISyncPolicy>(policy => policy.AllowOriginal() == allowOriginal)).As<ISyncPolicy>();
        container = builder.Build();
        ContainerProvider.SetContainer(container);
    }
}
