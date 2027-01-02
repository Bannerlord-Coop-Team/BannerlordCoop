using Common;
using GameInterface.Services.Issues.Framework.Finalization;
using HarmonyLib;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Apply the confirmed roster change to the owner's journal and any active village mission.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(MobileParty), nameof(MobileParty.OnHeroAdded))]
internal class FamilyFeudPickupPatches
{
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

        FollowPlayerInMission(hero);
    }

    private static void FollowPlayerInMission(Hero culprit)
    {
        if (Mission.Current == null || Agent.Main == null) return;
        var agent = Mission.Current.Agents.FirstOrDefault(a => a.Character == culprit.CharacterObject && a.IsActive());
        var group = agent?.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.GetBehaviorGroup<DailyBehaviorGroup>();
        if (group == null) return;
        var follow = group.AddBehavior<FollowAgentBehavior>();
        group.SetScriptedBehavior<FollowAgentBehavior>();
        follow.SetTargetAgent(Agent.Main);
    }
}
