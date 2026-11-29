using Common.Messaging;
using Common.Logging;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Villages.Messages;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Villages;

public interface IClientVillageHostileActionTracker
{
    /// <summary>[Client, game thread] Begin tracking a hostile-action request if none is pending.</summary>
    bool TryBeginRequest();
    /// <summary>[Client, game thread] Clear the pending latch and continuation encounter.</summary>
    void Complete();
    /// <summary>[Client, game thread] End a denied request by releasing the latch before closing its continuation encounter.</summary>
    void CompleteDenied();
    /// <summary>[Client, game thread] Park a raid continuation until the current encounter ends.</summary>
    void ParkRaidContinuation(Settlement settlement);
    /// <summary>[Client, game thread] Consume one-shot suppression for a refused Continue returning to the encounter menu.</summary>
    bool TryConsumeRefusedForceActionEncounterReturn(MapEvent mapEvent);
    /// <summary>[Client, game thread] Return to the encounter menu once without reopening the force-action menu.</summary>
    void SwitchToEncounterFromRefusedForceAction(MapEvent refusedMapEvent);
    /// <summary>[Client, game thread] Return to the encounter menu if still on a force-action menu for the open rejected battle.</summary>
    void ReturnFromRejectedForceAction(MapEvent rejectedMapEvent);
}

// Tracks client hostile-action requests, raid continuations, and refused force-action menu returns for one lifetime scope.
internal sealed class ClientVillageHostileActionTracker : IClientVillageHostileActionTracker, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<ClientVillageHostileActionTracker>();

    private const string ForceSuppliesMenuId = "force_supplies_village";
    private const string ForceVolunteersMenuId = "force_volunteers_village";

    private readonly IMessageBroker messageBroker;
    // A won raid's continuation, waiting for the current encounter to end.
    private ParkedRaidContinuation parkedRaidContinuation;
    // The encounter a continuation request opened, finished if the server denies it.
    private PlayerEncounter continuationEncounter;
    private MapEvent refusedForceActionEncounterReturn;
    private bool pending;

    public ClientVillageHostileActionTracker(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
        pending = false;
        parkedRaidContinuation = null;
        continuationEncounter = null;
        refusedForceActionEncounterReturn = null;
    }

    internal static bool IsOpenMapEvent(MapEvent mapEvent) =>
        !mapEvent.IsFinalized && mapEvent.BattleState == BattleState.None;

    internal static bool TryGetOpenForceAction(out MapEvent mapEvent)
    {
        mapEvent = PlayerEncounter.Battle ?? MapEvent.PlayerMapEvent;
        return mapEvent != null && IsOpenMapEvent(mapEvent);
    }

    public bool TryConsumeRefusedForceActionEncounterReturn(MapEvent mapEvent)
    {
        if (!ReferenceEquals(refusedForceActionEncounterReturn, mapEvent))
            return false;

        refusedForceActionEncounterReturn = null;
        return true;
    }

    public void SwitchToEncounterFromRefusedForceAction(MapEvent refusedMapEvent)
    {
        // Scope encounter suppression to one matching init during this switch.
        refusedForceActionEncounterReturn = refusedMapEvent;
        try
        {
            GameMenu.SwitchToMenu("encounter");
        }
        finally
        {
            refusedForceActionEncounterReturn = null;
        }
    }

    public void ReturnFromRejectedForceAction(MapEvent rejectedMapEvent)
    {
        if (!TryGetOpenForceAction(out var activeMapEvent) ||
            !ReferenceEquals(activeMapEvent, rejectedMapEvent))
            return;

        var menuId = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
        if (menuId != ForceSuppliesMenuId && menuId != ForceVolunteersMenuId)
            return;

        SwitchToEncounterFromRefusedForceAction(rejectedMapEvent);
    }

    public bool TryBeginRequest()
    {
        if (pending) return false;
        pending = true;
        return true;
    }

    public void Complete()
    {
        pending = false;
        continuationEncounter = null;
    }

    public void CompleteDenied()
    {
        var encounter = continuationEncounter;
        Complete();
        if (encounter == null || !ReferenceEquals(encounter, PlayerEncounter.Current))
            return;

        // Leave a live encounter or simulation alone when a denial races its start.
        if (encounter._mapEvent != null || encounter.BattleSimulation != null)
            return;

        encounter._stateHandled = true;
        PlayerEncounter.LeaveEncounter = true;
        PlayerEncounter.Finish(true);
    }

    public void ParkRaidContinuation(Settlement settlement)
    {
        parkedRaidContinuation = new ParkedRaidContinuation(settlement, PlayerEncounter.Current);
    }

    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload)
    {
        if (MissionState.Current != null || Mission.Current != null) return;
        // Wait for the pending reply, otherwise TryBeginRequest drops the continuation's request.
        if (pending) return;

        var parked = parkedRaidContinuation;
        if (parked == null) return;

        var settlement = parked.Settlement;
        if (PlayerCaptivity.IsCaptive)
        {
            parkedRaidContinuation = null;
            Logger.Information("Dropping parked raid continuation for {SettlementId}: captive", settlement.StringId);
            return;
        }

        var encounter = PlayerEncounter.Current;
        bool encounterReplaced = encounter != null && parked.Encounter != null && !ReferenceEquals(encounter, parked.Encounter);
        if (encounterReplaced)
        {
            parkedRaidContinuation = null;
            Logger.Information("Dropping parked raid continuation for {SettlementId}: encounter replaced", settlement.StringId);
            return;
        }

        bool encounterStillOpen = MobileParty.MainParty?.MapEvent != null ||
            (encounter != null && encounter.EncounterState != PlayerEncounterState.End);
        if (encounterStillOpen)
            return;

        parkedRaidContinuation = null;
        StartRaidContinuationEncounter(settlement);
    }

    private void StartRaidContinuationEncounter(Settlement settlement)
    {
        // The map-event teardown clears both parties before this continuation requests fresh approval.
        PlayerEncounter.Start();
        PlayerEncounter.Current.SetupFields(PartyBase.MainParty, settlement.Party);
        continuationEncounter = PlayerEncounter.Current;
        messageBroker.Publish(this, new VillageHostileActionAttempted(VillageHostileAction.Raid, MobileParty.MainParty, settlement));
    }

    private sealed class ParkedRaidContinuation
    {
        public ParkedRaidContinuation(Settlement settlement, PlayerEncounter encounter)
        {
            Settlement = settlement;
            Encounter = encounter;
        }

        public Settlement Settlement { get; }
        public PlayerEncounter Encounter { get; }
    }
}
