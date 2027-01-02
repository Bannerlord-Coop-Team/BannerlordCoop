using Common;
using Common.Messaging;
using GameInterface.Services.Alleys.Messages;
using GameInterface.Services.Locations;
using HarmonyLib;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using SandBox.Missions.MissionLogics;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Alleys.Patches;

/// <summary>
/// Routes alley acquisition (winning the alley fight and taking the alley over) to the server.
/// Only the starter sees the take-over UI after a shared fight. The
/// authoritative result is only fully known at the take-over party screen's done button. Since
/// <c>Alley.SetOwner</c> is server-authoritative (the host has no main hero), this captures that
/// result and sends it as a request instead of running the vanilla done button. The server checks it
/// and only then takes the troops out of the party and sends the overseer to the alley, so a refused
/// take over changes nothing on any peer.
/// </summary>
[HarmonyPatch(typeof(MissionAlleyHandler))]
internal class MissionAlleyHandlerPatches
{
    [HarmonyPatch(nameof(MissionAlleyHandler.StartCommonAreaBattle))]
    [HarmonyPrefix]
    private static bool StartCommonAreaBattlePrefix(TaleWorlds.CampaignSystem.Settlements.Alley alley)
    {
        if (ModInformation.IsServer) return true;
        var fight = ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) ? registry.Current : null;
        if (fight != null && !fight.CollectingAlley)
        {
            fight.Challenge(alley);
            return false;
        }
        if (fight != null)
            CampaignMission.Current.LastVisitedAlley = alley;
        if (ContainerProvider.TryResolve<IAlleyFightOwnerTracker>(out var fightOwnerTracker))
            fightOwnerTracker.Set(alley.Owner);
        return true;
    }

    [HarmonyPrefix]
    [HarmonyPatch("CheckAndTriggerConversationWithRivalThug")]
    private static bool CheckConversationPrefix()
        => !ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) || registry.Current?.Busy != true;

    [HarmonyPrefix]
    [HarmonyPatch("EndFight")]
    private static void EndFightPrefix()
    {
        // A guard puppet still ends the fight by proximity but has no local FightBehavior to disable.
        if (ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) && registry.Current != null)
            MissionAlleyHandler._guardAgents.RemoveAll(agent => agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator
                ?.GetBehaviorGroup<AlarmedBehaviorGroup>()?.GetBehavior<FightBehavior>() == null);
    }

    [HarmonyPatch("OnPartyScreenDoneClicked")]
    [HarmonyPrefix]
    private static bool OnPartyScreenDoneClickedPrefix(TroopRoster leftMemberRoster, TroopRoster rightMemberRoster, ref bool __result)
    {
        if (ModInformation.IsServer) return true;

        // Vanilla would send the overseer away and take the troops out of the party here. The server does
        // both once it accepts, so this only sends the request and lets the screen close.
        __result = true;

        if (!ContainerProvider.TryResolve<IAlleyFightOwnerTracker>(out var fightOwnerTracker)) return false;

        var alley = CampaignMission.Current?.LastVisitedAlley;
        if (alley == null || leftMemberRoster == null) return false;

        // The right roster is this screen's copy of the party. Putting the chosen troops back on it keeps the
        // screen's own Done from sending the troop move, which the server makes itself on an accepted take over.
        // TransferTroop never took the xp off the right roster, so the troops go back without it.
        foreach (var element in leftMemberRoster.GetTroopRoster())
        {
            if (element.Character != null && !element.Character.IsHero)
                rightMemberRoster?.AddToCounts(element.Character, element.Number, false, element.WoundedNumber, 0);
        }

        // The acquiring player owns the alley (like vanilla's SetOwner(Hero.MainHero)); the chosen
        // clan member in the roster is the separate overseer (AssignedClanMember).
        Hero owner = Hero.MainHero;
        if (owner == null) return false;

        Hero overseer = leftMemberRoster.GetTroopRoster()
            .FirstOrDefault(e => e.Character != null && e.Character.IsHero).Character?.HeroObject;
        if (overseer == null) return false;

        var previousOwner = fightOwnerTracker.Take();
        MessageBroker.Instance.Publish(alley, new AlleyAcquiredRequested(alley, owner, overseer, leftMemberRoster, previousOwner));
        return false;
    }
}
