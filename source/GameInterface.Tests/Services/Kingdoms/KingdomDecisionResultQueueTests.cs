using Common.Util;
using GameInterface.Services.Kingdoms;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Election;
using Xunit;

namespace GameInterface.Tests.Services.Kingdoms;

/// <summary>Checks fief result ordering and lifetime without opening the kingdom screen.</summary>
public class KingdomDecisionResultQueueTests
{
    private readonly KingdomDecisionResultQueue<object> results = new();
    private readonly SettlementClaimantDecision first = ObjectHelper.SkipConstructor<SettlementClaimantDecision>();
    private readonly SettlementClaimantDecision second = ObjectHelper.SkipConstructor<SettlementClaimantDecision>();

    [Fact]
    public void PendingResults_WaitForMatchingBallotsAndShowOnceInOrder()
    {
        var shown = new List<(SettlementClaimantDecision, object)>();
        var firstItem = new object();
        var secondItem = new object();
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
    public void Eligibility_IsRecheckedBeforeDisplayAndOnlySkippedResultsAreDiscarded()
    {
        bool eligible = true;
        results.Enqueue(first, () => eligible, _ => true);
        results.Enqueue(second, () => true, _ => true);

        Assert.True(results.TryGetPending(out var pending));
        Assert.Same(first, pending);
        eligible = false;
        Assert.True(results.TryGetPending(out pending));
        Assert.Same(second, pending);

        // Inspecting the queue on the map doesn't consume a result if eligibility returns.
        eligible = true;
        Assert.False(results.TryShowPending(second, new object()));
        Assert.True(results.TryGetPending(out pending));
        Assert.Same(first, pending);

        eligible = false;
        Assert.False(results.TryShowPending(first, new object()));
        eligible = true;
        Assert.True(results.TryShowPending(second, new object()));
        Assert.False(results.TryGetPending(out _));
    }

    [Fact]
    public void ClosingAnItem_LeavesOtherResultsUntilReset()
    {
        var closed = new object();
        var open = new object();
        results.MarkShowing(closed);
        results.MarkShowing(open);
        results.Enqueue(second, () => true, _ => true);

        results.Remove(closed);

        Assert.False(results.IsShowing(closed));
        Assert.True(results.IsShowing(open));
        Assert.True(results.TryGetPending(out var pending));
        Assert.Same(second, pending);

        results.Reset();

        Assert.False(results.IsShowing(open));
        Assert.False(results.TryGetPending(out _));
    }
}
