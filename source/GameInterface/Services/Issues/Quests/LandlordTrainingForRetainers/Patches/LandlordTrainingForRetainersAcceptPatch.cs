using Common;
using Common.Util;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// The server gives the borrowed troops and grain, so the owner's client keeps the rest of vanilla's accept.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal class LandlordTrainingForRetainersAcceptPatch
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPrefix]
    private static bool QuestAcceptedConsequencesPrefix(Quest __instance)
    {
        if (ModInformation.IsServer)
        {
            return true;
        }

        __instance.StartQuest();
        __instance._questGivenChar = MBObjectManager.Instance.GetObject<CharacterObject>(LandlordTrainingForRetainersTroopIds.Recruit);
        __instance._questTargetChar = MBObjectManager.Instance.GetObject<CharacterObject>(LandlordTrainingForRetainersTroopIds.Veteran);

        // Only the accepting game locks the two troop types in its party screen, so the synced field is written as a local change
        using (new AllowedThread())
        {
            __instance._questGivenChar.SetTransferableInPartyScreen(isTransferable: false);
            __instance._questTargetChar.SetTransferableInPartyScreen(isTransferable: false);
        }

        __instance._playerStartsQuestLog = __instance.AddDiscreteLog(
            __instance.QuestStartLog,
            new TextObject("{=wUb5h4a3}Trained Troops"),
            PartyBase.MainParty.MemberRoster.GetTroopCount(__instance._questTargetChar),
            __instance._borrowedTroopCount);
        return false;
    }
}
