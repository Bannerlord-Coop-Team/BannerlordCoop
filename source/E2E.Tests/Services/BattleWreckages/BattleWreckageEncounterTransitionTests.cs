using Common.Util;
using GameInterface.Services.BattleWreckages.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using Xunit.Abstractions;
using WreckageLeaveReason = TaleWorlds.CampaignSystem.CampaignBehaviors.BattleWreckageCampaignBehavior.WreckageLeaveReason;

namespace E2E.Tests.Services.BattleWreckages;

/// <summary>
/// The phase, time and leave rules of one player's wreckage encounter. CampaignTime's hour length comes from a running
/// campaign, so these run in the E2E environment, with explicit times and no clock patch.
/// </summary>
public class BattleWreckageEncounterTransitionTests : BattleWreckageTestBase
{
    private static readonly CampaignTime StartTime = new CampaignTime(1_000_000_000L);

    public BattleWreckageEncounterTransitionTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void Interrupt_KeepsTheTimeLeftAndRecordsTheInterrupt()
    {
        Server.Call(() =>
        {
            var encounter = CreateRunningEncounter(requiredHours: 10);
            var now = StartTime + CampaignTime.Hours(4);

            encounter.Interrupt(now);

            Assert.Equal(6, encounter.RequiredInvestigationDuration.ToHours, 3);
            Assert.Equal(now, encounter.LastInteractionTime);
            Assert.Equal(BattleWreckageEncounterPhase.Interrupted, encounter.Phase);
            Assert.Equal(CampaignTime.Zero, encounter.InvestigationStartTime);
        });
    }

    // Vanilla always leaves at least an hour to resume, even when the investigation already ran its full time
    [Fact]
    public void Interrupt_PastTheRequiredTime_LeavesOneHour()
    {
        Server.Call(() =>
        {
            var encounter = CreateRunningEncounter(requiredHours: 3);

            encounter.Interrupt(StartTime + CampaignTime.Hours(5));

            Assert.Equal(1, encounter.RequiredInvestigationDuration.ToHours, 3);
        });
    }

    [Fact]
    public void Start_AfterAnInterrupt_ResumesWithTheTimeLeftAndKeepsTheExpiry()
    {
        Server.Call(() =>
        {
            var encounter = CreateRunningEncounter(requiredHours: 10);
            var interruptedAt = StartTime + CampaignTime.Hours(4);
            encounter.Interrupt(interruptedAt);
            var resumedAt = interruptedAt + CampaignTime.Hours(2);

            encounter.Start(resumedAt);

            Assert.Equal(BattleWreckageEncounterPhase.Investigating, encounter.Phase);
            Assert.Equal(resumedAt, encounter.InvestigationStartTime);
            Assert.Equal(6, encounter.RequiredInvestigationDuration.ToHours, 3);
            Assert.Equal(interruptedAt, encounter.LastInteractionTime);
        });
    }

    // A resume after the results would roll and pay out again, so any leave finishes the investigation instead
    [Theory]
    [InlineData(WreckageLeaveReason.PlayerInterrupted)]
    [InlineData(WreckageLeaveReason.AbandonInvestigation)]
    [InlineData(WreckageLeaveReason.WreckageExpired)]
    public void GetEffectiveLeaveReason_AfterTheResults_FinishesTheInvestigation(WreckageLeaveReason requested)
    {
        Server.Call(() =>
        {
            var encounter = CreateRunningEncounter(requiredHours: 10);
            Assert.Equal(requested, encounter.GetEffectiveLeaveReason(requested));

            encounter.MarkResultsSent();

            Assert.Equal(WreckageLeaveReason.InvestigationCompleted, encounter.GetEffectiveLeaveReason(requested));
        });
    }

    [Theory]
    [InlineData(WreckageLeaveReason.PlayerInterrupted, true)]
    [InlineData(WreckageLeaveReason.LeaveWithoutInvestigation, false)]
    [InlineData(WreckageLeaveReason.AbandonInvestigation, false)]
    [InlineData(WreckageLeaveReason.InvestigationCompleted, false)]
    [InlineData(WreckageLeaveReason.WreckageExpired, false)]
    public void IsKeptAfterLeave_OnlyKeepsAnInterruptedInvestigation(WreckageLeaveReason reason, bool isKept)
    {
        Assert.Equal(isKept, BattleWreckageEncounter.IsKeptAfterLeave(reason));
    }

    private static BattleWreckageEncounter CreateRunningEncounter(float requiredHours)
    {
        var encounter = new BattleWreckageEncounter(
            ObjectHelper.SkipConstructor<Hero>(),
            ObjectHelper.SkipConstructor<BattleWreckage>(),
            CampaignTime.Hours(requiredHours));
        encounter.Start(StartTime);
        return encounter;
    }
}
