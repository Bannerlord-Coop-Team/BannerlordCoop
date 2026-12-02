using Common.Logging;
using Common.Messaging;
using GameInterface.Services.BattleWreckages.Data;
using GameInterface.Services.BattleWreckages.Messages;
using GameInterface.Services.Players;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.Party;
using WreckageLeaveReason = TaleWorlds.CampaignSystem.CampaignBehaviors.BattleWreckageCampaignBehavior.WreckageLeaveReason;

namespace GameInterface.Services.BattleWreckages.Interfaces;

public interface IBattleWreckageCampaignBehaviorInterface : IGameAbstraction
{
    /// <summary>[Server] Starts or resumes the player's investigation, unless another player holds the wreckage.</summary>
    WreckageEncounterStartResult StartWreckageEncounter(BattleWreckage battleWreckage, Hero mainHero, out CampaignTime requiredInvestigationDuration);

    /// <summary>[Server] Destroys idle wreckages and expires stale interrupts.</summary>
    void OnHourlyTick();

    /// <summary>[Server] Interrupts an attacked player's investigation.</summary>
    void OnPartyEncounter(PartyBase defenderParty);

    /// <summary>[Server] Ends a captured player's investigation.</summary>
    void OnHeroPrisonerTakenEvent(Hero hero);

    /// <summary>[Server] World half of vanilla LeaveWreckageEncounter, which tells the player's client to close.</summary>
    void LeaveWreckageEncounter(Hero mainHero, WreckageLeaveReason reason);

    /// <summary>[Server] Rolls the running investigation and pays its gold, null when there is nothing to roll.</summary>
    WreckageInvestigationOutcome SelectWreckageConsequences(Hero mainHero);

    /// <summary>[Server] Starts the rescue the player accepted.</summary>
    void AcceptRecoverTroops(Hero mainHero);

    /// <summary>[Server] Pauses or finishes disconnected players' investigations.</summary>
    void OnPlayerDisconnected();
}

public class BattleWreckageCampaignBehaviorInterface : IBattleWreckageCampaignBehaviorInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleWreckageCampaignBehaviorInterface>();

    private readonly IBattleWreckageEncounterTracker encounterTracker;
    private readonly IBattleWreckageInvestigationInterface investigationInterface;
    private readonly IPlayerManager playerManager;
    private readonly IMessageBroker messageBroker;

    public BattleWreckageCampaignBehaviorInterface(
        IBattleWreckageEncounterTracker encounterTracker,
        IBattleWreckageInvestigationInterface investigationInterface,
        IPlayerManager playerManager,
        IMessageBroker messageBroker)
    {
        this.encounterTracker = encounterTracker;
        this.investigationInterface = investigationInterface;
        this.playerManager = playerManager;
        this.messageBroker = messageBroker;
    }

    public WreckageEncounterStartResult StartWreckageEncounter(BattleWreckage battleWreckage, Hero mainHero, out CampaignTime requiredInvestigationDuration)
    {
        requiredInvestigationDuration = CampaignTime.Zero;

        if (!TryTakeWreckage(battleWreckage, mainHero)) return WreckageEncounterStartResult.Denied;

        encounterTracker.TryGetEncounter(mainHero, out var encounter);

        // The player got their results but never left the results menu, like after an attack on the loot screens,
        // so that investigation finishes first and its wreckage isn't rolled again
        if (encounter?.Phase == BattleWreckageEncounterPhase.ResultsSent)
        {
            LeaveWreckageEncounter(mainHero, WreckageLeaveReason.InvestigationCompleted);
            if (encounter.BattleWreckage == battleWreckage) return WreckageEncounterStartResult.NotStarted;

            encounter = null;
        }

        // Server half of vanilla SetCurrentEncounteredBattleWreckage, returning to the interrupted wreckage resumes its remaining time
        var isResumed = encounter != null && encounter.BattleWreckage == battleWreckage;
        if (!isResumed)
        {
            if (!investigationInterface.TryGetInvestigationDuration(battleWreckage, mainHero, out var rolledDuration))
            {
                return WreckageEncounterStartResult.NotStarted;
            }

            encounter = new BattleWreckageEncounter(mainHero, battleWreckage, rolledDuration);

            // Replaces any encounter at another wreckage, like vanilla switching _encounteredBattleWreckage
            encounterTracker.AddEncounter(encounter);
        }

        encounter.Start(CampaignTime.Now);
        requiredInvestigationDuration = encounter.RequiredInvestigationDuration;

        return isResumed ? WreckageEncounterStartResult.Resumed : WreckageEncounterStartResult.Started;
    }

    public void OnHourlyTick()
    {
        // The server has no encountered wreckage or visibility, so tracked encounters are what keep a wreckage alive
        for (int i = Campaign.Current.Wreckages.Count - 1; i >= 0; i--)
        {
            var battleWreckage = Campaign.Current.Wreckages[i];
            if (battleWreckage.IsWreckageDestroyable && !encounterTracker.IsHeld(battleWreckage))
            {
                battleWreckage.DestroyWreckage();
            }
        }

        // Like vanilla, an investigation expires and frees its wreckage a day after its last interrupt, even if it was resumed
        foreach (var encounter in encounterTracker.GetExpiredEncounters(CampaignTime.Now))
        {
            LeaveWreckageEncounter(encounter.Hero, WreckageLeaveReason.WreckageExpired);
        }
    }

    public void OnPartyEncounter(PartyBase defenderParty)
    {
        // Only players are tracked, so a tracked leader hero is a player being attacked mid investigation
        var hero = defenderParty.LeaderHero;
        if (hero == null || !encounterTracker.TryGetEncounter(hero, out var encounter)) return;

        // Re-interrupting would cut the time left and extend the lock, and on the loot screens it would clear the client's loot
        if (encounter.Phase != BattleWreckageEncounterPhase.Investigating) return;

        LeaveWreckageEncounter(hero, WreckageLeaveReason.PlayerInterrupted);
    }

    public void OnHeroPrisonerTakenEvent(Hero hero)
    {
        if (!encounterTracker.TryGetEncounter(hero, out _)) return;

        LeaveWreckageEncounter(hero, WreckageLeaveReason.WreckageExpired);
    }

    public void LeaveWreckageEncounter(Hero mainHero, WreckageLeaveReason reason)
    {
        if (!encounterTracker.TryGetEncounter(mainHero, out var encounter))
        {
            Logger.Debug("No wreckage encounter for {Hero} to leave with {Reason}", mainHero.StringId, reason);
            return;
        }

        // The roll is already paid out, so however the encounter ends it finishes the investigation, as the results menu would
        var effectiveReason = encounter.Phase == BattleWreckageEncounterPhase.ResultsSent
            ? WreckageLeaveReason.InvestigationCompleted
            : reason;

        switch (effectiveReason)
        {
            case WreckageLeaveReason.InvestigationCompleted:
                encounter.BattleWreckage.OnWreckageInvestigated();
                if (encounter.BattleWreckage.WreckageTypeCategory != BattleWreckage.WreckageType.Epic)
                {
                    encounter.BattleWreckage.DestroyWreckage();
                }
                break;
            case WreckageLeaveReason.AbandonInvestigation:
                if (mainHero.PartyBelongedTo is MobileParty party && !party.IsDisorganized)
                {
                    party.SetDisorganized(isDisorganized: true);
                }
                break;
            case WreckageLeaveReason.PlayerInterrupted:
                encounter.Interrupt(CampaignTime.Now);
                break;
        }

        // An interrupted investigation keeps its encounter so it can resume
        if (effectiveReason != WreckageLeaveReason.PlayerInterrupted)
        {
            encounterTracker.RemoveEncounter(mainHero);
        }

        var message = new WreckageEncounterLeft(mainHero, effectiveReason);
        messageBroker.Publish(this, message);
    }

    public WreckageInvestigationOutcome SelectWreckageConsequences(Hero mainHero)
    {
        if (!encounterTracker.TryGetEncounter(mainHero, out var encounter))
        {
            Logger.Debug("No wreckage encounter for {Hero} to select consequences for", mainHero.StringId);
            return null;
        }

        // A second request, like a double-click on the recover troops decline, would pay out a second roll
        if (encounter.Phase != BattleWreckageEncounterPhase.Investigating)
        {
            Logger.Debug("Wreckage encounter for {Hero} has no running investigation to select consequences for", mainHero.StringId);
            return null;
        }

        var outcome = investigationInterface.RollConsequences(encounter);
        if (outcome == null) return null;

        if (outcome.IsRecoverTroopsDecision)
        {
            encounter.RequireRecoverTroopsDecision(outcome.OverriddenConsequenceId, outcome.RecoverTroopCount, outcome.RequiredInvestigationDuration);
            return outcome;
        }

        encounter.MarkResultsSent();

        // Server half of vanilla ApplyWreckageInvestigationResults, the client gets the rest with the results
        if (outcome.LootedGoldAmount > 0)
        {
            GiveGoldAction.ApplyBetweenCharacters(null, mainHero, outcome.LootedGoldAmount, disableNotification: true);
        }

        return outcome;
    }

    public void AcceptRecoverTroops(Hero mainHero)
    {
        if (!encounterTracker.TryGetEncounter(mainHero, out var encounter))
        {
            Logger.Debug("No wreckage encounter for {Hero} to accept recover troops for", mainHero.StringId);
            return;
        }

        encounter.AcceptRecoverTroops(CampaignTime.Now);
    }

    public void OnPlayerDisconnected()
    {
        foreach (var encounter in encounterTracker.Encounters)
        {
            if (!playerManager.IsOwnerOfHeroDisconnected(encounter.Hero)) continue;

            // A player who leaves on the loot screens never reaches the results menu that finishes the investigation
            if (encounter.Phase == BattleWreckageEncounterPhase.ResultsSent)
            {
                LeaveWreckageEncounter(encounter.Hero, WreckageLeaveReason.InvestigationCompleted);
                continue;
            }

            // An interrupted encounter keeps the time it has left, interrupting it again would count from CampaignTime.Zero
            if (encounter.Phase != BattleWreckageEncounterPhase.Investigating) continue;

            // Kept like being attacked mid investigation, so the player resumes on reconnect until it expires
            LeaveWreckageEncounter(encounter.Hero, WreckageLeaveReason.PlayerInterrupted);
        }
    }

    // One player investigates a wreckage at a time, and an interrupted one keeps it for their resume unless they disconnected.
    // Investigated Epic remains only show the battle summary, so any number of players can view them
    private bool TryTakeWreckage(BattleWreckage battleWreckage, Hero mainHero)
    {
        var isRemains = battleWreckage.IsInvestigated && battleWreckage.WreckageTypeCategory == BattleWreckage.WreckageType.Epic;
        if (isRemains) return true;

        var holders = encounterTracker.GetHolders(battleWreckage, except: mainHero);
        if (holders.Any(holder => !playerManager.IsOwnerOfHeroDisconnected(holder.Hero))) return false;

        // A disconnected player's interrupted investigation ends early so whoever comes next can take the wreckage
        foreach (var holder in holders)
        {
            LeaveWreckageEncounter(holder.Hero, WreckageLeaveReason.WreckageExpired);
        }

        return true;
    }
}
