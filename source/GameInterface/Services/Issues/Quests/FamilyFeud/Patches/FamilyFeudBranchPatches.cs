using Common;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Send the conversation choice and the owner's mission facts through the quest branch coordinator.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class FamilyFeudBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.CulpritJoinedPlayersArmy))]
    [HarmonyPrefix]
    private static bool Recruit(Quest __instance)
    {
        if (!__instance.IsOngoing || __instance._culpritJoinedPlayerParty) return false;
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(__instance, (byte)FamilyFeudBranch.Recruit);
    }

    [HarmonyPatch(typeof(MobileParty), nameof(MobileParty.OnHeroAdded))]
    [HarmonyPostfix]
    private static void Joined(MobileParty __instance, Hero hero)
    {
        // Only the server adds the hero. The roster delta confirms pickup even if the conversation has closed.
        if (ModInformation.IsServer || __instance != MobileParty.MainParty) return;
        var quest = Campaign.Current?.QuestManager?.Quests?.OfType<Quest>()
            .FirstOrDefault(q => q.IsOngoing && !q._culpritJoinedPlayerParty && q._culprit == hero);
        if (quest == null) return;

        quest._culpritJoinedPlayerParty = true;
        using (new QuestJournalReplay()) quest.AddLog(quest.CulpritJoinedPlayerPartyLogText);
        if (__instance.CurrentSettlement != quest.QuestGiver.CurrentSettlement && !quest.IsTracked(quest._targetSettlement))
            quest.AddTrackedObject(quest._targetSettlement);

        if (Mission.Current == null || Agent.Main == null) return;
        var agent = Mission.Current.Agents.FirstOrDefault(a => a.Character == hero.CharacterObject && a.IsActive());
        var group = agent?.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.GetBehaviorGroup<DailyBehaviorGroup>();
        if (group == null) return;
        var follow = group.AddBehavior<FollowAgentBehavior>();
        group.SetScriptedBehavior<FollowAgentBehavior>();
        follow.SetTargetAgent(Agent.Main);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMissionEnd))]
    [HarmonyPrefix]
    private static bool MissionEnded(Quest __instance)
    {
        if (!__instance.IsOngoing || !__instance._checkForMissionEvents || ModInformation.IsServer) return false;
        __instance._notableAgent = null;
        __instance._culpritAgent = null;

        var facts = FamilyFeudBranch.None;
        if (Agent.Main == null) facts |= FamilyFeudBranch.OwnerKnockedOut;
        if (__instance._isCulpritDiedInMissionFight) facts |= FamilyFeudBranch.CulpritDead;
        if (__instance._persuationInDoneAndSuccessfull) facts |= FamilyFeudBranch.Persuaded;
        if (__instance._isNotableKnockedDownInMissionFight) facts |= FamilyFeudBranch.NotableKnockedDown;
        if (facts == FamilyFeudBranch.None) return false;
        if (__instance._playerBetrayedCulprit) facts |= FamilyFeudBranch.Betrayed;

        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.BeforeQuestBranch(__instance, (byte)facts);
        return false;
    }
}
