using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ComponentInterfaces;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Each co-op player deploys their own party, including small parties and non-leaders.
/// After initial spawn, skip the Order of Battle for wounded or rejoining players without
/// a live hero. They cannot place formations or start the battle.
/// </summary>
[HarmonyPatch(typeof(BattleInitializationModel), nameof(BattleInitializationModel.CanPlayerSideDeployWithOrderOfBattle))]
internal class CoopAllowPlayerDeploymentPatch
{
    [HarmonyPostfix]
    private static void Postfix(ref bool __result)
    {
        if (!BattleSpawnGate.IsCoopBattleActive)
            return;

        var mission = Mission.Current;
        // A sally-out defender never gets an initialized Order of Battle.
        if (mission.IsSallyOutBattle && mission.PlayerTeam.Side != BattleSideEnum.Attacker)
        {
            __result = false;
            return;
        }

        // MissionScreen needs a true result to frame the troops on maps without a preset camera.
        // SetupTeams checks again after both sides spawn, when we can check for a live hero.
        bool planning = mission.Mode == MissionMode.Deployment && !mission.IsInitialSpawnCompleted();
        // A party outside the walls is already placed, so it has nothing to deploy.
        bool entersOutside = mission.IsSiegeBattle && mission.GetMissionBehavior<SiegeReliefDeployment>()?.EnterOutside == true;
        __result = planning || (!entersOutside && LocalPlayerHeroOnField(mission));
    }

    // A wounded or downed player can enter a battle without a live hero to command the formations.
    internal static bool LocalPlayerHeroOnField(Mission mission)
    {
        var heroCharacter = Hero.MainHero?.CharacterObject;
        if (heroCharacter == null)
            return false;

        foreach (var agent in mission.Agents)
            if (agent.IsActive() && agent.Character == heroCharacter)
                return true;

        return false;
    }
}
