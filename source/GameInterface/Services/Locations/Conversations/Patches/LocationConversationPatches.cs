using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using SandBox.Conversation.MissionLogics;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Conversations.Patches;

/// <summary>
/// Client-side acquire/release for the location-conversation lock. Pending and held state lives in the
/// active client's lifetime scope so in-process clients cannot overwrite one another.
/// </summary>
[HarmonyPatch]
internal static class LocationConversationPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger(typeof(LocationConversationPatches));

    [HarmonyPatch(typeof(MissionConversationLogic), nameof(MissionConversationLogic.OnAgentInteraction))]
    [HarmonyPrefix]
    static bool OnAgentInteractionPrefix(MissionConversationLogic __instance, Agent userAgent, Agent agent)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (!ModInformation.IsClient) return true;
        if (!TryGetLockTarget(agent, out var locationId, out var characterId)) return true;
        if (__instance.ConversationManager?.IsConversationInProgress != false ||
            !__instance.IsThereAgentAction(userAgent, agent)) return true;
        if (!ContainerProvider.TryResolve<ILocationConversationClientState>(out var state)) return true;

        if (!state.TryBeginPending(agent, locationId, characterId, out var generation)) return false;

        MessageBroker.Instance.Publish(agent, new LocationConversationRequested(locationId, characterId, generation));
        return false;
    }

    /// <summary>Queue a hero's one-shot approach through the usual lock, without the manual interaction distance check.</summary>
    internal static void RequestScriptedConversation(Agent agent, Func<bool> stillWanted)
    {
        var mission = Mission.Current;
        if (!ModInformation.IsClient || mission == null || agent == null || agent._isDeleted || stillWanted == null) return;
        if (!TryGetLockTarget(agent, out var locationId, out var characterId))
        {
            Logger.Warning("Cannot start scripted conversation with {Character}, no lock target", agent.Character?.StringId);
            return;
        }
        if (!ContainerProvider.TryResolve<ILocationConversationClientState>(out var state))
        {
            Logger.Warning("Cannot start scripted conversation with {Character}, no conversation state", agent.Character?.StringId);
            return;
        }

        state.QueueScripted(agent, locationId, characterId, () => Mission.Current == mission &&
            stillWanted() && !agent._isDeleted && agent.IsActive());
    }

    [HarmonyPatch(typeof(MissionConversationLogic), nameof(MissionConversationLogic.OnMissionTick))]
    [HarmonyPostfix]
    private static void OnMissionTickPostfix(MissionConversationLogic __instance)
    {
        if (!ModInformation.IsClient || !ContainerProvider.TryResolve<ILocationConversationClientState>(out var state) ||
            !state.HasScripted || state.HasPendingOrHeld || __instance.ConversationManager?.IsConversationInProgress != false ||
            (ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) && registry.Current?.Busy == true) ||
            Agent.Main?.IsActive() != true) return;

        if (state.TryBeginScripted(Mission.Current.CurrentTime, out var request))
            MessageBroker.Instance.Publish(request.Agent,
                new LocationConversationRequested(request.LocationId, request.CharacterId, request.Generation));
    }

    private static bool TryGetLockTarget(Agent agent, out string locationId, out string characterId)
    {
        locationId = null;
        characterId = null;

        if (!(agent?.Character is CharacterObject character) || !character.IsHero) return false;

        var location = CampaignMission.Current?.Location;
        if (location == null || !ContainerProvider.TryResolve<IObjectManager>(out var objectManager)) return false;

        return objectManager.TryGetId(character, out characterId) &&
               objectManager.TryGetId(location, out locationId);
    }

    [HarmonyPatch(typeof(MissionConversationLogic), "OnConversationEnd")]
    [HarmonyPostfix]
    static void OnConversationEndPostfix()
    {
        if (!ContainerProvider.TryResolve<ILocationConversationClientState>(out var state)) return;
        if (state.HeldNpcKey == null) return;

        state.ClearHeld();
        MessageBroker.Instance.Publish(null, new LocationConversationEnded());
    }

    [HarmonyPatch(typeof(MissionConversationLogic), "OnBehaviorInitialize")]
    [HarmonyPostfix]
    static void OnBehaviorInitializePostfix()
    {
        ReleaseStaleLock();
    }

    [HarmonyPatch(typeof(MissionConversationLogic), "OnEndMission")]
    [HarmonyPostfix]
    static void OnEndMissionPostfix()
    {
        ReleaseStaleLock();
    }

    static void ReleaseStaleLock()
    {
        if (!ContainerProvider.TryResolve<ILocationConversationClientState>(out var state)) return;
        if (!state.Clear()) return;

        MessageBroker.Instance.Publish(null, new LocationConversationEnded());
    }

    internal static void StartApprovedConversation(
        ILocationConversationClientState state,
        int generation)
    {
        if (state == null || !state.TryTakePending(generation, out var pending)) return;

        var logic = Mission.Current != null ? MissionConversationLogic.Current : null;
        var conversationManager = Campaign.Current?.ConversationManager;

        if (logic == null || conversationManager == null || conversationManager.IsConversationInProgress ||
            (ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) && registry.Current?.Busy == true) ||
            pending.Agent == null || pending.Agent._isDeleted ||
            !pending.Agent.IsActive() || (pending.IsScripted &&
                (Agent.Main?.IsActive() != true || !pending.StillWanted())))
        {
            MessageBroker.Instance.Publish(null, new LocationConversationEnded());
            return;
        }

        state.Hold(LocationConversationTracker.ComposeKey(pending.LocationId, pending.CharacterId));
        try
        {
            logic.StartConversation(pending.Agent, setActionsInstantly: false);
        }
        catch
        {
            state.ClearHeld();
            MessageBroker.Instance.Publish(null, new LocationConversationEnded());
            throw;
        }
    }
}
