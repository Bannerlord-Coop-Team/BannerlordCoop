using Common;
using HarmonyLib;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// A fought sally out or village force action ends with PlayerEncounter.Finish leaving the settlement, but a client's
/// leave is dropped, so the party stays inside with no encounter. Ask for the settlement encounter again, like vanilla's
/// MenuHelper.EncounterLeaveConsequence and ForceSupplies/ForceVolunteersEventComponent.TryHandlePlayerEncounterEnd do.
/// </summary>
[HarmonyPatch]
internal class SettlementBattleFinishEncounterPatch
{
    // Server teardown sets State = WaitingRemoval before syncing the promoted LeaderParty, so capture
    // whether the local client led a decided force action as the map event enters teardown.
    private static readonly ConditionalWeakTable<MapEvent, Settlement> ForceActionReentrySettlements = new();

    [HarmonyPatch(typeof(MapEvent), nameof(MapEvent.State), MethodType.Setter)]
    [HarmonyPrefix]
    private static void CaptureForceActionLeaderPrefix(MapEvent __instance, MapEventState value)
    {
        if (ModInformation.IsServer || value != MapEventState.WaitingRemoval || __instance.IsFinalized) return;
        if (__instance.Component == null || !__instance.IsForceHostileAction() || !__instance.HasWinner) return;

        var mainParty = MobileParty.MainParty;
        if (mainParty == null || __instance.AttackerSide?.LeaderParty != mainParty.Party) return;

        var settlement = __instance.MapEventSettlement;
        if (settlement != null)
            ForceActionReentrySettlements.GetValue(__instance, _ => settlement);
    }

    [HarmonyPatch(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish))]
    [HarmonyPrefix]
    private static void Prefix(bool forcePlayerOutFromSettlement, out Settlement __state)
    {
        __state = null;
        if (ModInformation.IsServer || !forcePlayerOutFromSettlement) return;

        var mapEvent = PlayerEncounter.Current?._mapEvent;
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
        // before the fight asks for the village again itself
        if (ForceActionReentrySettlements.TryGetValue(mapEvent, out var capturedSettlement))
        {
            ForceActionReentrySettlements.Remove(mapEvent);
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

    [HarmonyPatch(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish))]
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
