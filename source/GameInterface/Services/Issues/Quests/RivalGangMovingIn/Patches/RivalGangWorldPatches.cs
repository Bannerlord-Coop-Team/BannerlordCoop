using Common;
using GameInterface.Services.Alleys.Handlers;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using Behavior = SandBox.Issues.RivalGangMovingInIssueBehavior;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Patches;

/// <summary>World events run on the server mirror. Only the owner runs the preparation menu and dialogues.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal static class RivalGangWorldPatches
{
    [HarmonyPatch(typeof(Behavior), nameof(Behavior.OnCheckForIssue))]
    [HarmonyPrefix]
    private static bool Offer() => ModInformation.IsServer;

    [HarmonyPatch(typeof(Behavior), nameof(Behavior.OnSessionLaunched))]
    [HarmonyPrefix]
    private static bool Menus() => ModInformation.IsClient;

    [HarmonyPatch(typeof(Behavior), nameof(Behavior.Instance), MethodType.Getter)]
    [HarmonyPrefix]
    private static bool OwnerQuest(ref Quest __result)
    {
        if (ModInformation.IsClient && ContainerProvider.TryResolve<IIssueOwnerResolver>(out var owners))
            __result = Campaign.Current.QuestManager.Quests.OfType<Quest>().FirstOrDefault(quest =>
                quest.IsOngoing && IssueManager.GetIssueOfQuest(quest) is Issue issue && owners.IsLocalOwner(issue));
        return false;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.InitializeQuestOnGameLoad))]
    [HarmonyPostfix]
    private static void RestorePreparation(Quest __instance)
    {
        // The owner's preparation log was mirrored to the save even when the client-only flag wasn't.
        if (ModInformation.IsServer || __instance._preparationsComplete) return;
        var text = __instance.OnQuestPreperationsCompletedLogText.Value;
        __instance._preparationsComplete = __instance.JournalEntries.Any(log => log.LogText?.Value == text);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.HourlyTick))]
    [HarmonyPrefix]
    private static bool PrepareAtNight(Quest __instance) => ModInformation.IsClient && Behavior.Instance == __instance;

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.HourlyTick))]
    [HarmonyPostfix]
    private static void Hourly()
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.RunAsOwners<Quest>(quest =>
            {
                if (quest.QuestDueTime.IsPast) quest.CompleteQuestWithTimeOut();
            });
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnSiegeEventStarted))]
    [HarmonyPostfix]
    private static void Siege(SiegeEvent siegeEvent)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.RunAsOwners<Quest>(quest => quest.OnSiegeEventStarted(siegeEvent));
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.CanHeroDie))]
    [HarmonyPostfix]
    private static void ProtectLeaders(Hero hero, KillCharacterAction.KillCharacterActionDetail causeOfDeath, ref bool result)
    {
        if (!result || !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return;
        var canDie = result;
        dispatcher.RunAsOwners<Quest>(quest => quest.OnHeroCanDieInfoIsRequested(hero, causeOfDeath, ref canDie));
        result = canDie;
    }

    // Both hooks run after the alley handler accepts the request, while the original gang is still known.
    [HarmonyPatch(typeof(AlleyManagementHandler), "ApplyAcquisitionRelationPenalties")]
    [HarmonyPostfix]
    private static void Occupied(Hero owner, Hero displacedOwner) => Attacked(owner, displacedOwner);

    [HarmonyPatch(typeof(AlleyManagementHandler), "ApplyClearRelationChanges")]
    [HarmonyPostfix]
    private static void Cleared(Hero clearer, Alley alley) => Attacked(clearer, alley.Owner);

    private static void Attacked(Hero player, Hero gangLeader)
    {
        if (gangLeader == null || !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return;
        dispatcher.RunAsOwner<Quest>(player, quest =>
        {
            if (quest._isReadyToBeFinalized) return;
            if (gangLeader == quest._rivalGangLeader) quest.OnPlayerAttackedRivalGangAlley();
            else if (gangLeader == quest.QuestGiver) quest.OnPlayerAttackedQuestGiverAlley();
        });
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool Timeout(Quest __instance)
    {
        if (ModInformation.IsClient) return false;
        // ApplyQuestFailConsequences destroys the rival before OnFinalize.
        if (ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles)) battles.Release(__instance);
        return true;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool End(Quest __instance)
    {
        if (ModInformation.IsClient)
        {
            if (ContainerProvider.TryResolve<RivalGangEncounterHandler>(out var handler)) handler.Cancel(__instance);
            return false;
        }

        if (ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles)) battles.Release(__instance);
        return true;
    }

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
    [HarmonyPrefix]
    private static void Dismissed(IssueBase __instance)
    {
        if (ModInformation.IsServer && __instance.IssueQuest is Quest quest && quest.IsOngoing) quest.OnFinalize();
    }

    [HarmonyPatch(typeof(Behavior), nameof(Behavior.SyncData))]
    [HarmonyPostfix]
    private static void Save(IDataStore dataStore)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles))
            battles.SyncData(dataStore);
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnGameLoadFinished))]
    [HarmonyPostfix]
    private static void Loaded()
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles))
            battles.RecoverAfterLoad();
    }
}
