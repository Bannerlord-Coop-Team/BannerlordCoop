using Common;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// A fought sally out or village force action ends with PlayerEncounter.Finish leaving the settlement, but a client's
/// leave is dropped, so the party stays inside with no encounter. Ask for the settlement encounter again, like vanilla's
/// MenuHelper.EncounterLeaveConsequence and ForceSupplies/ForceVolunteersEventComponent.TryHandlePlayerEncounterEnd do.
/// </summary>
[HarmonyPatch(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish))]
internal class SettlementBattleFinishEncounterPatch
{
    [HarmonyPrefix]
    private static void Prefix(bool forcePlayerOutFromSettlement, out Settlement __state)
    {
        __state = null;
        if (ModInformation.IsServer) return;

        var encounter = PlayerEncounter.Current;
        bool hasHostileActions = ContainerProvider.TryResolve<IVillageHostileActionInterface>(out var hostileActions);
        try
        {
            if (!forcePlayerOutFromSettlement) return;

            var mapEvent = encounter?._mapEvent;
            // v1.5 reads the battle type from the component, which a client's map event can lack
            if (mapEvent?.Component == null) return;

            // Finish only calls LeaveSettlement for a party that isn't attached to an army
            var mainParty = MobileParty.MainParty;
            if (mainParty.AttachedTo != null) return;

            bool isSallyOut = mapEvent.IsSallyOut || mapEvent.IsBlockadeSallyOut;
            if (isSallyOut)
            {
                __state = mapEvent.MapEventSettlement;
                return;
            }

            // Like vanilla's DoEnd, only a decided force action sends its leader back into the village (#2619), a Leave
            // before the fight asks for the village again itself.
            if (hasHostileActions &&
                hostileActions.TryConsumeForceActionReentrySettlement(encounter, mapEvent, out var capturedSettlement))
            {
                __state = capturedSettlement;
                return;
            }

            // FinalizeEventAux promotes the next attacker on teardown, so finalized events only trust the captured leader.
            if (mapEvent.IsFinalized) return;

            bool ledForceAction = mapEvent.IsForceHostileAction() && mapEvent.HasWinner &&
                mapEvent.AttackerSide?.LeaderParty == mainParty.Party;
            if (ledForceAction)
                __state = mapEvent.MapEventSettlement;
        }
        finally
        {
            // Drop any reentry snapshot tied to this encounter even on Finish(false) or when _mapEvent was cleared first.
            if (hasHostileActions)
                hostileActions.ClearForceActionReentrySettlement(encounter);
        }
    }

    [HarmonyPostfix]
    private static void Postfix(Settlement __state)
    {
        if (__state == null) return;
        if (PlayerEncounter.Current != null) return;
        if (PlayerCaptivity.IsCaptive) return;
        if (MobileParty.MainParty?.CurrentSettlement != __state) return;

        EncounterManager.StartSettlementEncounter(MobileParty.MainParty, __state);
    }
}
