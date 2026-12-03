using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Library;
using WreckageLeaveReason = TaleWorlds.CampaignSystem.CampaignBehaviors.BattleWreckageCampaignBehavior.WreckageLeaveReason;

namespace GameInterface.Services.BattleWreckages.Data;

public enum BattleWreckageEncounterPhase
{
    Investigating,
    // Only holds the time left for a resume
    Interrupted,
    // Vanilla only finishes the investigation from the client's results menu, so until then this stops a resume rolling again
    ResultsSent,
}

/// <summary>
/// One player's copy of the encounter state vanilla keeps on BattleWreckageCampaignBehavior for the single main hero
/// </summary>
public class BattleWreckageEncounter
{
    public BattleWreckageEncounter(Hero hero, BattleWreckage battleWreckage, CampaignTime requiredInvestigationDuration)
    {
        Hero = hero;
        BattleWreckage = battleWreckage;
        RequiredInvestigationDuration = requiredInvestigationDuration;
    }

    public Hero Hero { get; }
    public BattleWreckage BattleWreckage { get; }
    public BattleWreckageEncounterPhase Phase { get; private set; }
    public CampaignTime InvestigationStartTime { get; private set; }
    public CampaignTime RequiredInvestigationDuration { get; private set; }
    // Kept through a resume, because vanilla expires an investigation a day after its last interrupt
    public CampaignTime LastInteractionTime { get; private set; }
    public string OverriddenConsequenceId { get; private set; } = string.Empty;
    public bool IsOverriddenConsequenceAccepted { get; private set; }
    public int RecoverTroopCountsToAdd { get; private set; }

    public void Start(CampaignTime now)
    {
        Phase = BattleWreckageEncounterPhase.Investigating;
        InvestigationStartTime = now;
    }

    /// <summary>
    /// Pauses a running investigation like vanilla's PlayerInterrupted leave: keeps the time left, at least an hour,
    /// and records when it was interrupted so it can expire.
    /// </summary>
    public void Interrupt(CampaignTime now)
    {
        // Interrupting again would count from CampaignTime.Zero, cutting the time left and pushing back the expiry
        if (Phase != BattleWreckageEncounterPhase.Investigating) return;

        var elapsed = now - InvestigationStartTime;
        var remainingHours = MathF.Max(1f, (float)(RequiredInvestigationDuration.ToHours - elapsed.ToHours));
        RequiredInvestigationDuration = CampaignTime.Hours(remainingHours);
        LastInteractionTime = now;
        Phase = BattleWreckageEncounterPhase.Interrupted;
        InvestigationStartTime = CampaignTime.Zero;
    }

    // Like vanilla's hourly check, a never interrupted encounter has a zero LastInteractionTime and doesn't expire
    public bool HasExpired(CampaignTime now)
    {
        return LastInteractionTime != CampaignTime.Zero &&
            (now - LastInteractionTime).ToHours > BattleWreckageCampaignBehavior.InterruptedSnapshotExpiryAsHours;
    }

    // The roll is already paid out, so however the encounter ends it finishes the investigation, as the results menu would
    public WreckageLeaveReason GetEffectiveLeaveReason(WreckageLeaveReason requested)
    {
        return Phase == BattleWreckageEncounterPhase.ResultsSent ? WreckageLeaveReason.InvestigationCompleted : requested;
    }

    // An interrupted investigation keeps its encounter so it can resume
    public static bool IsKeptAfterLeave(WreckageLeaveReason reason)
    {
        return reason == WreckageLeaveReason.PlayerInterrupted;
    }

    public void MarkResultsSent()
    {
        Phase = BattleWreckageEncounterPhase.ResultsSent;
    }

    // The next roll skips the overriding consequence, and applies it too once the player accepts
    public void RequireRecoverTroopsDecision(int recoverTroopCount, CampaignTime requiredInvestigationDuration)
    {
        OverriddenConsequenceId = BattleWreckageCampaignBehavior.RecoverTroopsConsequenceId;
        RecoverTroopCountsToAdd = recoverTroopCount;
        RequiredInvestigationDuration = requiredInvestigationDuration;
    }

    // Same as vanilla game_menu_recover_troops_accept_consequence
    public void AcceptRecoverTroops(CampaignTime now)
    {
        IsOverriddenConsequenceAccepted = true;
        InvestigationStartTime = now;
    }
}
