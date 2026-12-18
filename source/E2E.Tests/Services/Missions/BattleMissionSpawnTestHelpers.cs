using System;
using System.Collections.Generic;
using Common.Util;
using E2E.Tests.Environment.MockEngine;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Services.Missions;

internal static class BattleMissionSpawnTestHelpers
{
    internal static DefaultBattleMissionAgentSpawnLogic CreateSpawnLogic(Mission mission)
    {
        // The native constructor needs a scene timer, which headless tests do not create.
        var spawnLogic = ObjectHelper.SkipConstructor<DefaultBattleMissionAgentSpawnLogic>();
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_phases").SetValue(spawnLogic,
            new[] { new List<MissionSpawnPhase>(), new List<MissionSpawnPhase>() });
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_numberOfTroopsInTotal").SetValue(spawnLogic, new int[2]);
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_battleSideSpawnContexts").SetValue(spawnLogic,
            new[]
            {
                new MissionBattleSideSpawnContext(spawnLogic, BattleSideEnum.Defender, null, isPlayerSide: false),
                new MissionBattleSideSpawnContext(spawnLogic, BattleSideEnum.Attacker, null, isPlayerSide: true),
            });
        spawnLogic.Mission = mission;
        AccessTools.Field(typeof(Mission), "_initialAgentCountPerSide").SetValue(mission, new int[2]);
        return spawnLogic;
    }

    internal sealed class HeadlessSpawnEngine : IDisposable
    {
        private readonly Harmony harmony = new Harmony("e2e.tests.battle-headless-spawn");
        private static Action duringInit;

        public HeadlessSpawnEngine()
        {
            // The option store asks the native layer for the system language during static initialization.
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.Engine.Utilities), "GetSystemLanguage"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(HeadlessSpawnEngine), nameof(SystemLanguage))));
            // Enabling the spawner would start native deployment while tests inspect the initialized phases.
            harmony.Patch(AccessTools.Method(typeof(DefaultBattleMissionAgentSpawnLogic), "CheckDeployment"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(HeadlessSpawnEngine), nameof(SkipDeployment))));
        }

        public void DuringInit(Action action)
        {
            // Run the action right after native Init to simulate a refresh landing during initialization.
            duringInit = action;
            harmony.Patch(AccessTools.Method(typeof(DefaultBattleMissionAgentSpawnLogic),
                nameof(DefaultBattleMissionAgentSpawnLogic.InitWithSinglePhase)),
                postfix: new HarmonyMethod(typeof(HeadlessSpawnEngine), nameof(AfterNativeInit)));
        }

        private static void AfterNativeInit() => duringInit?.Invoke();

        private static bool SystemLanguage(ref string __result)
        {
            __result = "English";
            return false;
        }

        private static bool SkipDeployment(ref bool __result)
        {
            __result = false;
            return false;
        }

        public void Dispose()
        {
            duringInit = null;
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
