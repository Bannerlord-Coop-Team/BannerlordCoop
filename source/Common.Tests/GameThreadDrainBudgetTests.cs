using Xunit;
using Common;

namespace Common.Tests;

/// <summary>Verifies frame budgets preserve queue order, cancellation and runtime ownership.</summary>
[Collection(nameof(GameThreadCollection))]
public class GameThreadDrainBudgetTests : IDisposable
{
    private readonly int previousGameThreadId = GameThread.Instance.GameThreadId;

    public void Dispose() => GameThread.Instance.RestoreGameThread(previousGameThreadId);

    [Fact]
    public void BudgetDefersRemainingWorkAndPreservesOrder()
    {
        var queue = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(queue);
        GameThread.Instance.MarkGameThread();
        var applied = new List<int>();
        using var budget = GameThread.Instance.LimitFrameDrain(TimeSpan.FromTicks(1));
        GameThread.EnqueueSafe(() => applied.Add(1));
        GameThread.EnqueueSafe(() => applied.Add(2));
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.Equal(new[] { 1 }, applied);
        Assert.Equal(1, GameThread.Instance.QueueLength);
        budget.Dispose();
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.Equal(new[] { 1, 2 }, applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrainedActions_EachRunUnderTheirOwnSession_AndThePumpSessionIsRestored(bool limited)
    {
        var queue = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(queue);
        GameThread.Instance.MarkGameThread();
        using var budget = limited ? GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1)) : null;
        using var ended = new CancellationTokenSource();
        ended.Cancel();
        using var otherSession = new CancellationTokenSource();
        bool sameSessionActionRan = false;
        bool otherSessionActionEntered = false;
        bool otherSessionActionRan = false;
        bool sessionRestoredActionRan = false;
        bool pumpSessionRanAfterDrain = false;

        // An inline Run drops its action once the ambient session has ended, which shows the session each action saw.
        GameThread.EnqueueSafe(() => GameThread.Run(() => sameSessionActionRan = true));
        using (GameThread.ActivateCancellation(otherSession.Token))
        {
            GameThread.EnqueueSafe(() =>
            {
                otherSessionActionEntered = true;
                otherSession.Cancel();
                GameThread.Run(() => otherSessionActionRan = true);
            });
        }
        GameThread.EnqueueSafe(() => GameThread.Run(() => sessionRestoredActionRan = true));
        using (GameThread.ActivateCancellation(ended.Token))
        {
            GameThread.Instance.Update(TimeSpan.Zero);
            GameThread.Run(() => pumpSessionRanAfterDrain = true);
        }

        Assert.True(sameSessionActionRan);
        Assert.True(otherSessionActionEntered);
        Assert.False(otherSessionActionRan);
        Assert.True(sessionRestoredActionRan);
        Assert.False(pumpSessionRanAfterDrain);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchFromThePumpSession_RestoresThePumpSessionAfterAnotherSessionsAction(bool limited)
    {
        var queue = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(queue);
        GameThread.Instance.MarkGameThread();
        using var budget = limited ? GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1)) : null;
        using var pumpSession = new CancellationTokenSource();
        bool sessionlessActionRan = false;
        bool pumpSessionRanAfterDrain = false;

        // The first action matches the pump, so no batch scope opens and only the last action's own scope restores it.
        using (GameThread.ActivateCancellation(pumpSession.Token))
        {
            GameThread.EnqueueSafe(() => { });
        }
        GameThread.EnqueueSafe(() => sessionlessActionRan = true);
        using (GameThread.ActivateCancellation(pumpSession.Token))
        {
            GameThread.Instance.Update(TimeSpan.Zero);
            pumpSession.Cancel();
            GameThread.Run(() => pumpSessionRanAfterDrain = true);
        }

        Assert.True(sessionlessActionRan);
        Assert.False(pumpSessionRanAfterDrain);
    }

    [Fact]
    public void BudgetAndTimeoutBelongToTheirOriginalRuntime()
    {
        var first = new GameThread.QueueContext();
        var second = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(first);
        using var budget = GameThread.Instance.LimitFrameDrain(TimeSpan.FromMilliseconds(8), TimeSpan.FromMinutes(5));
        Assert.Equal(1, GameThread.Instance.FrameDrainLimitCount);
        Assert.Equal(TimeSpan.FromMinutes(5), GameThread.Instance.EffectiveBlockingTimeout);
        using (GameThread.ActivateQueue(second))
        {
            Assert.Equal(0, GameThread.Instance.FrameDrainLimitCount);
            Assert.Equal(GameThread.BlockingTimeout, GameThread.Instance.EffectiveBlockingTimeout);
            budget.Dispose();
            Assert.Equal(0, GameThread.Instance.FrameDrainLimitCount);
        }
        Assert.Equal(0, GameThread.Instance.FrameDrainLimitCount);
        Assert.Equal(GameThread.BlockingTimeout, GameThread.Instance.EffectiveBlockingTimeout);
    }

    [Fact]
    public void NestedPumpDoesNotRunNewWorkAsPartOfOuterFrame()
    {
        var queue = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(queue);
        GameThread.Instance.MarkGameThread();
        using var budget = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1));
        var applied = new List<int>();
        GameThread.EnqueueSafe(() =>
        {
            applied.Add(1);
            GameThread.Instance.Update(TimeSpan.Zero);
            GameThread.EnqueueSafe(() => applied.Add(3));
        });
        GameThread.EnqueueSafe(() => applied.Add(2));
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.Equal(new[] { 1, 2 }, applied);
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.Equal(new[] { 1, 2, 3 }, applied);
    }

    [Fact]
    public void DiscardCancelsOldFrameWithoutConsumingReplacementWork()
    {
        var queue = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(queue);
        GameThread.Instance.MarkGameThread();
        using var budget = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1));
        var applied = new List<int>();
        GameThread.EnqueueSafe(() =>
        {
            applied.Add(1);
            GameThread.Instance.DiscardQueuedActions();
            GameThread.EnqueueSafe(() => applied.Add(3));
        });
        GameThread.EnqueueSafe(() => applied.Add(2));
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.Equal(new[] { 1 }, applied);
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.Equal(new[] { 1, 3 }, applied);
    }

    [Fact]
    public void FailedActionCancelsOriginalWaitersButLeavesLaterWorkQueued()
    {
        var queue = new GameThread.QueueContext();
        using var active = GameThread.ActivateQueue(queue);
        GameThread.Instance.MarkGameThread();
        using var budget = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1));
        using var waiter = new EventWaitHandle(false, EventResetMode.ManualReset);
        bool laterRan = false;
        var failed = new GameThread.QueuedAction(() =>
        {
            GameThread.EnqueueSafe(() => laterRan = true);
            throw new InvalidOperationException("failed application");
        }, null, "failure", default);
        var abandoned = new GameThread.QueuedAction(() => Assert.Fail("stale waiter ran"), waiter, "waiter", default);
        queue.queue.Enqueue(failed);
        queue.queue.Enqueue(abandoned);
        Assert.Throws<InvalidOperationException>(() => GameThread.Instance.Update(TimeSpan.Zero));
        Assert.True(waiter.WaitOne(TimeSpan.Zero));
        Assert.Throws<OperationCanceledException>(abandoned.ThrowIfNotExecuted);
        Assert.False(laterRan);
        GameThread.Instance.Update(TimeSpan.Zero);
        Assert.True(laterRan);
    }
}
