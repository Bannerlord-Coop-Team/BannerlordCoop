using Common.Util;
using GameInterface.Services.Kingdoms;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.KingdomManagement.Decisions.ItemTypes;
using Xunit;

namespace GameInterface.Tests.Services.Kingdoms;

/// <summary>Checks fief result ordering and eligibility without opening the kingdom screen.</summary>
public class SettlementDecisionResultQueueTests
{
    private readonly SettlementDecisionResultQueue results = new();
    private readonly SettlementClaimantDecision first = ObjectHelper.SkipConstructor<SettlementClaimantDecision>();
    private readonly SettlementClaimantDecision second = ObjectHelper.SkipConstructor<SettlementClaimantDecision>();

    [Fact]
    public void PendingResults_WaitForMatchingBallotsAndShowOnceInOrder()
    {
        var shown = new List<(SettlementClaimantDecision, DecisionItemBaseVM)>();
        var firstItem = ObjectHelper.SkipConstructor<DecisionItemBaseVM>();
        var secondItem = ObjectHelper.SkipConstructor<DecisionItemBaseVM>();
        results.Enqueue(first, () => true, item =>
        {
            shown.Add((first, item));
            return true;
        });
        results.Enqueue(second, () => true, item =>
        {
            shown.Add((second, item));
            return true;
        });

        Assert.False(results.TryShowPending(second, secondItem));
        Assert.True(results.TryGetPending(out var pending));
        Assert.Same(first, pending);
        Assert.True(results.TryShowPending(first, firstItem));
        Assert.True(results.TryShowPending(second, secondItem));
        Assert.False(results.TryGetPending(out _));
        Assert.Equal(new[] { (first, firstItem), (second, secondItem) }, shown);
    }

    [Fact]
    public void TryGetPending_SkipsIneligibleResultWithoutDiscardingIt()
    {
        bool eligible = false;
        results.Enqueue(first, () => eligible, _ => true);
        results.Enqueue(second, () => true, _ => true);

        Assert.True(results.TryGetPending(out var pending));
        Assert.Same(second, pending);

        eligible = true;
        Assert.True(results.TryGetPending(out pending));
        Assert.Same(first, pending);
    }

    [Fact]
    public void TryShowPending_DiscardsIneligibleResultsAheadOfTheBallot()
    {
        bool eligible = false;
        results.Enqueue(first, () => eligible, _ => true);
        results.Enqueue(second, () => true, _ => true);

        Assert.True(results.TryShowPending(second, ObjectHelper.SkipConstructor<DecisionItemBaseVM>()));

        eligible = true;
        Assert.False(results.TryGetPending(out _));
    }
}
