using Common;
using Common.Logging;
using HarmonyLib;
using Serilog;
using System;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// Leaves the borrowed troops of an ended quest to the server, which knows who else still trains theirs and who is in a battle.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal static class LandlordTrainingForRetainersCleanupPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger(typeof(LandlordTrainingForRetainersCleanupPatches));

    // Vanilla takes the troops back from PartyBase.MainParty, which throws for an owner with no party and is not the owner's on a client
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnCanceled))]
    [HarmonyPrefix]
    private static bool CanceledPrefix(Quest __instance)
    {
        var ownerParty = MobileParty.MainParty;
        return ModInformation.IsServer && ownerParty != null && !Run(service => service.TakeTroopsBack(__instance, ownerParty));
    }

    // Vanilla's loop would also convert the troops other players are still training, and on a client only in that client's own copy
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizePrefix(Quest __instance) => ModInformation.IsServer && !Run(service => service.FinalizeTroops(__instance));

    // Vanilla's IssueFinalized drops the quest without ending it, which would leave the borrowed troops with a player who is gone
    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
    [HarmonyPrefix]
    private static void IssueFinalizedPrefix(IssueBase __instance) => Run(service => service.DismissTroops(__instance));

    // OnMapEventEnded is too early, the parties only leave the battle after it
    [HarmonyPatch(typeof(MapEvent), nameof(MapEvent.FinalizeEventAux))]
    [HarmonyPostfix]
    private static void BattleEndedPostfix() => Run(service => service.CleanAfterBattle());

    // False when the service could not be reached, so the server's endings fall back to vanilla
    private static bool Run(Action<ILandlordTrainingForRetainersService> action, [CallerMemberName] string patch = null)
    {
        if (!ModInformation.IsServer || !ContainerProvider.TryResolve<ILandlordTrainingForRetainersService>(out var service))
        {
            return false;
        }

        // Caught so a failed cleanup doesn't throw into the vanilla code ending the quest or the battle
        try
        {
            action(service);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Train Troops {patch} failed", patch);
        }

        return true;
    }
}
