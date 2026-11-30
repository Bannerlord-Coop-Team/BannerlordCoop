using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorJournalPatches
{
    [HarmonyPatch(nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimeoutPrefix(Quest __instance)
    {
        // The server writes the failure state and penalty. The owner's client opens the farewell conversation.
        if (ModInformation.IsServer)
        {
            __instance.AddLog(__instance.FailTimedOutQuestLogText);
            __instance.RelationshipChangeWithQuestGiver = -10;
            __instance._showQuestFailedConversation = true;
            return false;
        }

        var onOpenMap = Settlement.CurrentSettlement == null && PlayerEncounter.Current == null &&
            MapEvent.PlayerMapEvent == null && GameStateManager.Current.ActiveState is MapState;
        if (onOpenMap)
        {
            CampaignMapConversation.OpenConversation(new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty),
                new ConversationCharacterData(__instance._youngHero.CharacterObject, PartyBase.MainParty));
        }
        return false;
    }

    [HarmonyPatch(nameof(Quest.OnCompleteWithSuccess))]
    [HarmonyPrefix]
    private static void SuccessLogPrefix(Quest __instance)
    {
        // Write the success line before FinalizeQuest so the OnFinalize journal send includes it.
        if (ModInformation.IsServer) __instance.AddLog(__instance.SuccessQuestLogText);
    }
}
