using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Missions.Messages;
using Missions.Services.Network;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Naval;

[HarmonyPatch(typeof(CampaignMission))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalRaidMissionPatches
{
    // Naval village raids are single player for now, so the server holds the battle before this client opens vanilla's mission
    [HarmonyPatch(nameof(CampaignMission.OpenNavalRaidMission))]
    [HarmonyPrefix]
    private static bool OpenNavalRaidMissionPrefix(ref IMission __result, out string __state)
    {
        __state = null;
        if (ModInformation.IsServer) return true;

        __result = null;
        if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager) ||
            !objectManager.TryGetIdWithLogging(PlayerEncounter.Battle, out var mapEventId) ||
            !objectManager.TryGetIdWithLogging(MobileParty.MainParty, out var partyId)) return false;

        if (BattleStartCoordinator.Instance?.RequestBlocking(BattleStartMode.Mission, mapEventId, partyId) != true)
        {
            // The server may still accept a request that timed out here.
            AnswerUnopenedStart(mapEventId);
            return false;
        }

        __state = mapEventId;
        return true;
    }

    // A finalizer, so it also runs when vanilla throws while opening the mission.
    [HarmonyPatch(nameof(CampaignMission.OpenNavalRaidMission))]
    [HarmonyFinalizer]
    private static void OpenNavalRaidMissionFinalizer(IMission __result, string __state)
    {
        if (__state == null) return;
        if (__result is not Mission mission)
        {
            AnswerUnopenedStart(__state);
            return;
        }
        if (!ContainerProvider.TryResolve<INetwork>(out var network) ||
            !ContainerProvider.TryResolve<IControllerIdProvider>(out var controllerIdProvider) ||
            !ContainerProvider.TryResolve<IMessageBroker>(out var messageBroker) ||
            !ContainerProvider.TryResolve<IMissionContext>(out var missionContext)) return;

        network.SendAll(new NetworkMissionEntered(controllerIdProvider.ControllerId, __state, missionContext.Generation));
        mission.AddMissionBehavior(new NavalRaidMissionMembershipLogic(network, controllerIdProvider.ControllerId, __state));
        // A raid scene without landing points throws in vanilla's deployment end (Bjorenbyr, #4953); the guard ends the mission
        // instead of the tick catch rerunning the team setup, which spawns the fleet again each time.
        mission.AddMissionBehavior(new NavalSetupGuard(messageBroker));
    }

    // The reply that opens a raid names no reservation, and the refusal doesn't need one: it reaches the server before this
    // player's next request, and nobody else can start the raid, so no newer join of theirs exists yet.
    private static void AnswerUnopenedStart(string mapEventId)
    {
        if (ContainerProvider.TryResolve<INetwork>(out var network))
            network.SendAll(new NetworkBattleOpenRefused(mapEventId, Guid.Empty));
    }
}

/// <summary>
/// [Client] Leaves the mission instance the single-player naval raid mission entered, so the server releases the battle.
/// A disconnect releases it the same way.
/// </summary>
internal class NavalRaidMissionMembershipLogic : MissionLogic
{
    private readonly INetwork network;
    private readonly string controllerId;
    private readonly string mapEventId;

    public NavalRaidMissionMembershipLogic(INetwork network, string controllerId, string mapEventId)
    {
        this.network = network;
        this.controllerId = controllerId;
        this.mapEventId = mapEventId;
    }

    public override void OnEndMissionInternal()
    {
        network.SendAll(new NetworkMissionLeft(controllerId, mapEventId));
        base.OnEndMissionInternal();
    }
}
