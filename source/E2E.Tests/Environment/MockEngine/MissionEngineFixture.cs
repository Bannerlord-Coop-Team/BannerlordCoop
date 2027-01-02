using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autofac;
using E2E.Tests.Environment.Instance;
using GameInterface;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Agents.Packets;
using SandBox;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Environment.MockEngine;

/// <summary>
/// Installs Harmony prefixes that redirect the engine calls the coop battle flow makes — <see cref="Mission"/>
/// and <see cref="Agent"/> members — onto a per-client <see cref="MockMission"/> mirror, so spawn/damage/death
/// can run headless. Uses a dedicated <see cref="Harmony"/> instance and unpatches on <see cref="Dispose"/>
/// (shared-static Harmony made lifetime patching order-flaky). Create one per test with <c>using</c>.
/// <para>
/// The active client is the one inside <c>instance.Call(...)</c>: that scope sets the active container, which
/// the <c>Mission.Current</c> shim maps to its <see cref="MockMission"/>. Agent members resolve via the global
/// <see cref="AgentMirror"/> side-table, so they work regardless of which client owns the agent.
/// </para>
/// </summary>
public sealed class MissionEngineFixture : IDisposable
{
    private const int FirstInvalidMockActionIndex = 1000000;
    private const int FirstMockOrderGestureIndex = 990001;
    private static readonly string[] MockOrderGestureNames =
    {
        "act_command_unarmed",
        "act_command_follow_unarmed_leftstance",
        "act_horse_command_follow_unarmed",
        "act_horse_command_unarmed",
        "act_horse_command_follow",
    };
    private readonly Harmony harmony = new("e2e.mockengine");
    private static readonly Dictionary<ILifetimeScope, MockMission> ByContainer = new();
    private Action? restoreProximityAgentApi;

    public MissionEngineFixture()
    {
        // Mission statics / members
        Prefix(typeof(Mission), "get_Current", nameof(Mission_get_Current));
        Prefix(typeof(PartyBase), "get_MainParty", nameof(PartyBase_get_MainParty));
        Prefix(typeof(Mission), nameof(Mission.GetShootDifficulty), nameof(Mission_GetShootDifficulty));
        Prefix(typeof(Mission), "get_CurrentTime", nameof(Mission_get_CurrentTime));
        // Shim the getter's callee, not Mission.get_DamageToPlayerMultiplier: CoopTournamentLauncher's difficulty-model
        // patch, if compiled before any fixture detours the getter, inlines it and bypasses a prefix there.
        Prefix(typeof(BannerlordConfig), nameof(BannerlordConfig.GetDamageToPlayerMultiplier), nameof(BannerlordConfig_GetDamageToPlayerMultiplier));
        Prefix(typeof(Mission), nameof(Mission.EndMission), nameof(Mission_EndMission));
        Prefix(typeof(MBEditor), "get_EditModeEnabled", nameof(MBEditor_get_EditModeEnabled));
        Prefix(typeof(AgentProximityMap), nameof(AgentProximityMap.BeginSearch), nameof(AgentProximityMap_BeginSearch));
        Prefix(typeof(AgentProximityMap), nameof(AgentProximityMap.FindNext), nameof(AgentProximityMap_FindNext));
        Prefix(typeof(Mission), nameof(Mission.GetClosestFleePositionForAgent), nameof(Mission_GetClosestFleePositionForAgent));
        Prefix(typeof(Mission), nameof(Mission.OnAgentFleeing), nameof(Mission_OnAgentFleeing));
        Prefix(typeof(Mission), nameof(Mission.SpawnAgent), nameof(Mission_SpawnAgent));
        Prefix(typeof(Mission), nameof(Mission.SpawnTroop), nameof(Mission_SpawnTroop));
        // The BR-110 budget counts native objects until deletion via Mission.AllAgents.
        Prefix(typeof(Mission), "get_Agents", nameof(Mission_get_Agents));
        Prefix(typeof(Mission), "get_AllAgents", nameof(Mission_get_AllAgents));
        Prefix(typeof(Mission), "get_MainAgent", nameof(Mission_get_MainAgent));
        Prefix(typeof(Mission), "get_InitialPlayerAgent", nameof(Mission_get_InitialPlayerAgent));
        Prefix(typeof(Mission), "set_MainAgent", nameof(Mission_set_MainAgent));
        Prefix(typeof(Mission), nameof(Mission.FindAgentWithIndex), nameof(Mission_FindAgentWithIndex));
        Prefix(typeof(Mission), "get_Teams", nameof(Mission_get_Teams));
        // Per-side teams — the reinforcement spawn resolves the side's team to field a new party into.
        Prefix(typeof(Mission), "get_AttackerTeam", nameof(Mission_get_AttackerTeam));
        Prefix(typeof(Mission), "get_DefenderTeam", nameof(Mission_get_DefenderTeam));
        Prefix(typeof(Mission), "get_AttackerAllyTeam", nameof(Mission_get_AttackerAllyTeam));
        Prefix(typeof(Mission), "get_DefenderAllyTeam", nameof(Mission_get_DefenderAllyTeam));
        Prefix(typeof(Mission), "get_PlayerEnemyTeam", nameof(Mission_get_PlayerEnemyTeam));
        Prefix(typeof(Mission), "get_PlayerAllyTeam", nameof(Mission_get_PlayerAllyTeam));
        Prefix(typeof(Mission), "get_SceneName", nameof(Mission_get_SceneName));
        // The non-host retreat despawn filters the retreater's troops by the player team's side.
        Prefix(typeof(Mission), "get_PlayerTeam", nameof(Mission_get_PlayerTeam));
        Prefix(typeof(Mission), "set_PlayerTeam", nameof(Mission_set_PlayerTeam));
        Prefix(typeof(Team), "get_Side", nameof(Team_get_Side));
        // BattleAgentLogic's hit reward reads the teams' validity and leader.
        Prefix(typeof(Team), "get_IsValid", nameof(Team_get_IsValid));
        Prefix(typeof(Team), "get_Leader", nameof(Team_get_Leader));
        Prefix(typeof(Team), "get_ActiveAgents", nameof(Team_get_ActiveAgents));
        harmony.Patch(
            AccessTools.Method(typeof(Mission.TeamCollection), nameof(Mission.TeamCollection.Add), new[]
            {
                typeof(BattleSideEnum), typeof(uint), typeof(uint), typeof(Banner), typeof(bool), typeof(bool), typeof(bool),
            }),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(MissionTeamCollection_Add))));
        // Settlement population is a native presentation/AI boundary. The composed location fixture supplies
        // the roster-driven spawn callback, while these shims let the production director and suppression
        // patches decide whether the boundary runs.
        harmony.Patch(
            AccessTools.Method(typeof(MissionAgentHandler), nameof(MissionAgentHandler.SpawnLocationCharacters)),
            prefix: new HarmonyMethod(
                AccessTools.Method(typeof(MissionEngineFixture), nameof(MissionAgentHandler_SpawnLocationCharacters)),
                Priority.Last));
        harmony.Patch(
            AccessTools.Method(typeof(MissionAgentHandler), nameof(MissionAgentHandler.SpawnDefaultLocationCharacter)),
            prefix: new HarmonyMethod(
                AccessTools.Method(typeof(MissionEngineFixture), nameof(MissionAgentHandler_SpawnDefaultLocationCharacter)),
                Priority.Last));
        foreach (string methodName in new[]
        {
            nameof(SandBoxHelpers.MissionHelper.SpawnHorses),
            nameof(SandBoxHelpers.MissionHelper.SpawnSheeps),
            nameof(SandBoxHelpers.MissionHelper.SpawnCows),
            nameof(SandBoxHelpers.MissionHelper.SpawnHogs),
            nameof(SandBoxHelpers.MissionHelper.SpawnGeese),
            nameof(SandBoxHelpers.MissionHelper.SpawnChicken),
        })
        {
            harmony.Patch(
                AccessTools.Method(typeof(SandBoxHelpers.MissionHelper), methodName),
                prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(MissionEngineFixture), nameof(LocationAnimalPopulation)),
                    Priority.Last));
        }

        // Agent members
        Prefix(typeof(Agent), "get_Controller", nameof(Agent_get_Controller));
        Prefix(typeof(Agent), "set_Controller", nameof(Agent_set_Controller));
        Prefix(typeof(Agent), "get_Health", nameof(Agent_get_Health));
        Prefix(typeof(Agent), "set_Health", nameof(Agent_set_Health));
        Prefix(typeof(Agent), "get_Index", nameof(Agent_get_Index));
        Prefix(typeof(Agent), "get_Character", nameof(Agent_get_Character));
        Prefix(typeof(BasicCharacterObject), nameof(BasicCharacterObject.GetStepSize), nameof(BasicCharacterObject_GetStepSize));
        Prefix(typeof(Agent), "get_Team", nameof(Agent_get_Team));
        Prefix(typeof(Agent), nameof(Agent.SetTeam), nameof(Agent_SetTeam));
        Prefix(typeof(Agent), "get_Position", nameof(Agent_get_Position));
        Prefix(typeof(Agent), "get_Equipment", nameof(Agent_get_Equipment));
        Prefix(typeof(Agent), "get_SpawnEquipment", nameof(Agent_get_SpawnEquipment));
        Prefix(typeof(Agent), "get_BodyPropertiesValue", nameof(Agent_get_BodyPropertiesValue));
        Prefix(typeof(Agent), "get_ClothingColor1", nameof(Agent_get_ClothingColor1));
        Prefix(typeof(Agent), "get_ClothingColor2", nameof(Agent_get_ClothingColor2));
        Prefix(typeof(Agent), "get_CurrentlyUsedGameObject", nameof(Agent_get_CurrentlyUsedGameObject));
        Prefix(typeof(Agent), nameof(Agent.UseGameObject), nameof(Agent_UseGameObject));
        Prefix(typeof(Agent), nameof(Agent.StopUsingGameObject), nameof(Agent_StopUsingGameObject));
        Prefix(typeof(Agent), nameof(Agent.StopUsingGameObjectMT), nameof(Agent_StopUsingGameObject));
        Prefix(typeof(Agent), "get_Name", nameof(Agent_get_Name));
        Prefix(typeof(Agent), nameof(Agent.IsActive), nameof(Agent_IsActive));
        Prefix(typeof(Agent), "get_State", nameof(Agent_get_State));
        Prefix(typeof(Agent), nameof(Agent.CreateBloodBurstAtLimb), nameof(Agent_CreateBloodBurstAtLimb));
        // Runs last so BattleAgentFleeingFormationClearedPatch's prefix sees the agent's formation before this replacement clears it.
        harmony.Patch(
            AccessTools.Method(typeof(Agent), nameof(Agent.OnFleeing)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(Agent_OnFleeing)), Priority.Last));
        // Puppet classification (LocationPvpBlockPatch): human/mount/rider resolve via the mirror.
        Prefix(typeof(Agent), "get_IsHuman", nameof(Agent_get_IsHuman));
        Prefix(typeof(Agent), "get_IsMount", nameof(Agent_get_IsMount));
        Prefix(typeof(Agent), "get_RiderAgent", nameof(Agent_get_RiderAgent));
        Prefix(typeof(Agent), nameof(Agent.AddComponent), nameof(Agent_AddComponent));
        Prefix(typeof(Agent), nameof(Agent.RemoveComponent), nameof(Agent_RemoveComponent));
        // Location puppets attach a dormant CampaignAgentComponent to the mirror after spawning.
        harmony.Patch(
            AccessTools.Method(typeof(Agent), nameof(Agent.GetComponent))
                .MakeGenericMethod(typeof(CampaignAgentComponent)),
            prefix: new HarmonyMethod(AccessTools.Method(
                typeof(MissionEngineFixture), nameof(Agent_GetCampaignAgentComponent))));
        harmony.Patch(
            AccessTools.Method(typeof(CampaignAgentComponent), nameof(CampaignAgentComponent.CreateAgentNavigator), Type.EmptyTypes),
            prefix: new HarmonyMethod(AccessTools.Method(
                typeof(MissionEngineFixture), nameof(CampaignAgentComponent_CreateAgentNavigator))));
        harmony.Patch(
            AccessTools.Constructor(typeof(CommonAIComponent), new[] { typeof(Agent) }),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(CommonAIComponent_ctor))));

        // RegisterBlow is overloaded — pin the (Blow, in AttackCollisionData) signature. It runs last so a blow
        // a coop prefix suppressed (a hit on a puppet) is not applied, like the native HandleBlow it replaces.
        harmony.Patch(
            AccessTools.Method(typeof(Agent), nameof(Agent.RegisterBlow), new[] { typeof(Blow), typeof(AttackCollisionData).MakeByRefType() }),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(Agent_RegisterBlow)), Priority.Last));

        // Team / Formation — host-migration adoption (ConvertPuppetToHostAi + the Charge order).
        Prefix(typeof(Agent), "get_Formation", nameof(Agent_get_Formation));
        Prefix(typeof(Agent), "set_Formation", nameof(Agent_set_Formation));
        Prefix(typeof(Agent), "get_IsPaused", nameof(Agent_get_IsPaused));
        Prefix(typeof(Agent), nameof(Agent.SetIsAIPaused), nameof(Agent_SetIsAIPaused));
        Prefix(typeof(Agent), nameof(Agent.SetAlarmState), nameof(Agent_SetAlarmState));
        Prefix(typeof(Agent), nameof(Agent.ResetEnemyCaches), nameof(Agent_ResetEnemyCaches));
        Prefix(typeof(Agent), nameof(Agent.FadeIn), nameof(Agent_FadeIn));
        // The routed-blow attacker check (and the battle's visibility sweep) reads an agent's render switch.
        Prefix(typeof(Agent), nameof(Agent.GetRenderCheckEnabled), nameof(Agent_GetRenderCheckEnabled));
        // Retreat/adoption paths: own-party classification reads the origin, the adoption clears a mount's
        // interpolation target, and the retreat despawn fades the withdrawing troops out.
        Prefix(typeof(Agent), "get_Origin", nameof(Agent_get_Origin));
        Prefix(typeof(Agent), "get_MountAgent", nameof(Agent_get_MountAgent));
        Prefix(typeof(Agent), nameof(Agent.FadeOut), nameof(Agent_FadeOut));
        // Mount identity (#1750): registration, routing and death sync read the rider/mount relationship;
        // the movement sync's SyncMountState also assigns MountAgent and reads HasMount.
        Prefix(typeof(Agent), "get_HasMount", nameof(Agent_get_HasMount));
        Prefix(typeof(Agent), "set_MountAgent", nameof(Agent_set_MountAgent));
        // MakeDead is still used by non-battle despawn paths — pin the full (bool, ActionIndexCache, int)
        // signature (the int is a defaulted param callers don't see).
        harmony.Patch(
            AccessTools.Method(typeof(Agent), nameof(Agent.MakeDead), new[] { typeof(bool), typeof(ActionIndexCache), typeof(int) }),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(Agent_MakeDead))));
        // Callers pass ActionIndexCache.act_none, whose TYPE INITIALIZER creates dozens of named actions, each
        // resolving its index through MBAnimation.GetActionCodeWithName — a native engine call that throws
        // headless and would poison the type for the whole process (a failed cctor is cached). Answer
        // "unresolved" (-1) instead so the cctor completes.
        Prefix(typeof(MBAnimation), nameof(MBAnimation.GetActionCodeWithName), nameof(MBAnimation_GetActionCodeWithName));
        Prefix(typeof(AgentActionData), "GetActionNameWithCode", nameof(AgentActionData_GetActionNameWithCode));
        Prefix(typeof(AgentActionData), "GetCurrentActionSpeed", nameof(AgentActionData_GetCurrentActionSpeed));
        Prefix(typeof(MBGlobals), nameof(MBGlobals.GetActionSet), nameof(MBGlobals_GetActionSet));
        harmony.Patch(
            AccessTools.Method(typeof(MonsterExtensions), nameof(MonsterExtensions.FillAnimationSystemData), new[]
            {
                typeof(Monster), typeof(MBActionSet), typeof(float), typeof(bool),
            }),
            prefix: new HarmonyMethod(AccessTools.Method(
                typeof(MissionEngineFixture), nameof(MonsterExtensions_FillAnimationSystemData))));
        Prefix(typeof(Agent), "get_ActionSet", nameof(Agent_get_ActionSet));
        Prefix(typeof(Agent), nameof(Agent.SetActionSet), nameof(Agent_SetActionSet));
        Prefix(typeof(MBActionSet), nameof(MBActionSet.GetActionAnimationDuration), nameof(MBActionSet_GetActionAnimationDuration));
        // Standalone mount movement: a masterless horse's own AgentMountData capture/apply reads and writes
        // the movement natives, and the apply path's staleness guard compares agent.Mission to Mission.Current.
        Prefix(typeof(Agent), "get_Mission", nameof(Agent_get_Mission));
        Prefix(typeof(Agent), "get_LookDirection", nameof(Agent_get_LookDirection));
        Prefix(typeof(Agent), "set_LookDirection", nameof(Agent_set_LookDirection));
        Prefix(typeof(Agent), nameof(Agent.GetMovementDirection), nameof(Agent_GetMovementDirection));
        Prefix(typeof(Agent), nameof(Agent.SetMovementDirection), nameof(Agent_SetMovementDirection));
        Prefix(typeof(Agent), nameof(Agent.TeleportToPosition), nameof(Agent_TeleportToPosition));
        Prefix(typeof(Agent), "get_MovementLockedState", nameof(Agent_get_MovementLockedState));
        Prefix(typeof(Agent), nameof(Agent.GetTargetPosition), nameof(Agent_GetTargetPosition));
        Prefix(typeof(Agent), nameof(Agent.GetTargetDirection), nameof(Agent_GetTargetDirection));
        Prefix(typeof(Agent), nameof(Agent.SetTargetAgent), nameof(Agent_SetTargetAgent));
        Prefix(typeof(Agent), nameof(Agent.SetTargetPosition), nameof(Agent_SetTargetPosition));
        Prefix(typeof(Agent), nameof(Agent.SetTargetPositionAndDirection), nameof(Agent_SetTargetPositionAndDirection));
        Prefix(typeof(Agent), nameof(Agent.ClearTargetFrame), nameof(Agent_ClearTargetFrame));
        Prefix(typeof(Agent), nameof(Agent.GetRealGlobalVelocity), nameof(Agent_GetRealGlobalVelocity));
        Prefix(typeof(Agent), nameof(Agent.GetMaximumForwardUnlimitedSpeed), nameof(Agent_GetMaximumForwardUnlimitedSpeed));
        Prefix(typeof(Agent), nameof(Agent.GetMaximumSpeedLimit), nameof(Agent_GetMaximumSpeedLimit));
        Prefix(typeof(Agent), nameof(Agent.SetMaximumSpeedLimit), nameof(Agent_SetMaximumSpeedLimit));
        Prefix(typeof(Agent), nameof(Agent.SetWieldedItemIndexAsClient), nameof(Agent_SetWieldedItemIndexAsClient));
        Prefix(typeof(Agent), nameof(Agent.SetWeaponAmountInSlot), nameof(Agent_SetWeaponAmountInSlot));
        Prefix(typeof(Agent), nameof(Agent.GetPrimaryWieldedItemIndex), nameof(Agent_GetPrimaryWieldedItemIndex));
        Prefix(typeof(Agent), nameof(Agent.GetOffhandWieldedItemIndex), nameof(Agent_GetOffhandWieldedItemIndex));
        // Rebuild callers warmed by earlier tests after their native wield boundaries are patched.
        harmony.Patch(AccessTools.Method(typeof(AgentEquipmentData), nameof(AgentEquipmentData.Apply)),
            postfix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(EquipmentApplyPostfix))));
        harmony.Patch(AccessTools.Method(typeof(AgentEquipmentData), "TryApplyForAction"),
            postfix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(EquipmentApplyPostfix))));
        Prefix(typeof(Agent), "get_MovementInputVector", nameof(Agent_get_MovementInputVector));
        Prefix(typeof(Agent), "set_MovementInputVector", nameof(Agent_set_MovementInputVector));
        Prefix(typeof(Agent), nameof(Agent.AddAcceleration), nameof(Agent_AddAcceleration));
        // Action and mount snapshots use these shims so discrete animations can be captured and replayed headless.
        Prefix(typeof(Agent), nameof(Agent.GetCurrentAction), nameof(Agent_GetCurrentAction));
        Prefix(typeof(Agent), nameof(Agent.GetIsLeftStance), nameof(Agent_GetIsLeftStance));
        Prefix(typeof(Agent), nameof(Agent.GetCurrentActionType), nameof(Agent_GetCurrentActionType));
        Prefix(typeof(Agent), nameof(Agent.GetCurrentActionStage), nameof(Agent_GetCurrentActionStage));
        Prefix(typeof(Agent), nameof(Agent.GetCurrentActionDirection), nameof(Agent_GetCurrentActionDirection));
        Prefix(typeof(Agent), nameof(Agent.GetDefendMovementFlag), nameof(Agent_GetDefendMovementFlag));
        Prefix(typeof(Agent), nameof(Agent.GetCurrentAnimationFlag), nameof(Agent_GetCurrentAnimationFlag));
        Prefix(typeof(Agent), nameof(Agent.GetCurrentActionProgress), nameof(Agent_GetCurrentActionProgress));
        Prefix(typeof(Agent), nameof(Agent.SetCurrentActionProgress), nameof(Agent_SetCurrentActionProgress));
        Prefix(typeof(Agent), nameof(Agent.SetCurrentActionSpeed), nameof(Agent_SetCurrentActionSpeed));
        Prefix(typeof(Agent), nameof(Agent.SetActionChannel), nameof(Agent_SetActionChannel));
        Prefix(typeof(Agent), "get_MovementFlags", nameof(Agent_get_MovementFlags));
        Prefix(typeof(Agent), "set_MovementFlags", nameof(Agent_set_MovementFlags));
        Prefix(typeof(Agent), "get_EventControlFlags", nameof(Agent_get_EventControlFlags));
        Prefix(typeof(Agent), "set_EventControlFlags", nameof(Agent_set_EventControlFlags));
        Prefix(typeof(Agent), nameof(Agent.GetScriptedFlags), nameof(Agent_GetScriptedFlags));
        Prefix(typeof(Agent), nameof(Agent.SetScriptedFlags), nameof(Agent_SetScriptedFlags));
        Prefix(typeof(Agent), "get_CrouchMode", nameof(Agent_get_CrouchMode));
        Prefix(typeof(Agent), nameof(Agent.IsInWater), nameof(Agent_IsInWater));
        Prefix(typeof(Agent), "get_CurrentGuardMode", nameof(Agent_get_CurrentGuardMode));
        Prefix(typeof(Agent), nameof(Agent.SetWeaponGuard), nameof(Agent_SetWeaponGuard));
        Prefix(typeof(Agent), nameof(Agent.ResetGuard), nameof(Agent_ResetGuard));
        Prefix(typeof(Team), nameof(Team.GetFormation), nameof(Team_GetFormation));
        Prefix(typeof(Formation), nameof(Formation.SetControlledByAI), nameof(Formation_SetControlledByAI));
        Prefix(typeof(Formation), nameof(Formation.SetMovementOrder), nameof(Formation_SetMovementOrder));
        // The adoption/reclaim bookkeeping keys formations in a HashSet, but the native GetHashCode/Equals
        // overrides read engine state a skip-ctor shell doesn't have (NRE) — which silently aborted every
        // MULTI-agent adoption after the first agent's conversion headless (single-agent tests never noticed:
        // the throw came after that agent was already converted). Mocked shells hash and compare by identity.
        harmony.Patch(
            AccessTools.DeclaredMethod(typeof(Formation), nameof(GetHashCode))
                ?? throw new MissingMethodException(typeof(Formation).FullName, nameof(GetHashCode)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(Formation_GetHashCode))));
        var formationEquals = AccessTools.DeclaredMethod(typeof(Formation), nameof(Equals), new[] { typeof(object) });
        if (formationEquals != null)
        {
            harmony.Patch(formationEquals,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), nameof(Formation_Equals))));
        }
    }

    /// <summary>Create + register a mock mission for a client. Call inside that client's scope.</summary>
    public MockMission CreateMission(EnvironmentInstance instance)
    {
        var mock = new MockMission();
        ByContainer[instance.Container] = mock;
        return mock;
    }

    private void Prefix(Type type, string method, string patch)
    {
        var target = AccessTools.Method(type, method) ?? throw new MissingMethodException(type.FullName, method);
        harmony.Patch(target, prefix: new HarmonyMethod(AccessTools.Method(typeof(MissionEngineFixture), patch)));
    }

    private static void EquipmentApplyPostfix() { }

    private static bool TryActiveMock(out MockMission mock)
    {
        mock = null;
        return ContainerProvider.TryGetContainer(out var container) && ByContainer.TryGetValue(container, out mock);
    }

    // ---- Mission shims ----
    private static bool PartyBase_get_MainParty(ref PartyBase __result)
    {
        if (!TryActiveMock(out var mock) || mock.MainParty == null) return true;
        __result = mock.MainParty;
        return false;
    }

    private static bool Mission_get_Current(ref Mission __result)
    {
        if (!TryActiveMock(out var mock)) return true;
        __result = mock.Shell;
        return false;
    }

    private static bool Mission_GetShootDifficulty(Mission __instance, ref float __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.ShootDifficulty;
        return false;
    }

    // The MovementOrder ctor reads Mission.Current.CurrentTime (to seed a Timer); supply a value for mock shells
    // so building MovementOrder.MovementOrderCharge during host-migration adoption doesn't NRE headless.
    private static bool Mission_get_CurrentTime(Mission __instance, ref float __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.CurrentTime;
        return false;
    }

    private static bool BannerlordConfig_GetDamageToPlayerMultiplier(ref float __result)
    {
        if (!TryActiveMock(out var mock)) return true;
        __result = mock.DamageToPlayerMultiplier;
        return false;
    }

    private static bool MBEditor_get_EditModeEnabled(ref bool __result)
    {
        if (!TryActiveMock(out _)) return true;
        __result = false;
        return false;
    }

    private static bool Mission_EndMission(Mission __instance)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        mock.EndMissionCalled = true;
        return false;
    }

    /// <summary>Installs the headless agent API for vanilla proximity checks until the fixture is disposed.</summary>
    /// <param name="isEnemy">Answers the engine's agent hostility check; every agent is an enemy when omitted.</param>
    public void UseProximityAgentApi(Func<bool>? isEnemy = null)
    {
        if (restoreProximityAgentApi != null) return;

        var originalAgentApi = MBAPI.IMBAgent;
        MBAPI.IMBAgent = DispatchProxy.Create<IMBAgent, ProximityAgentApi>();
        ProximityAgentApi.IsEnemy = isEnemy ?? (() => true);
        restoreProximityAgentApi = () =>
        {
            MBAPI.IMBAgent = originalAgentApi;
            ProximityAgentApi.IsEnemy = () => true;
        };
    }

    /// <summary>Represents a nearby hostile agent before the engine has started moving it in retreat mode.</summary>
    public class ProximityAgentApi : DispatchProxy
    {
        internal static Func<bool> IsEnemy = () => true;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IMBAgent.IsEnemy) => IsEnemy(),
            nameof(IMBAgent.GetAIStateFlags) => Agent.AIStateFlag.Alarmed,
            nameof(IMBAgent.IsRetreating) => false,
            nameof(IMBAgent.SetRetreatMode) => null,
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }

    private static bool AgentProximityMap_BeginSearch(Mission mission, ref AgentProximityMap.ProximityMapSearchStruct __result)
    {
        if (!MockMission.ForShell(mission, out var mock)) return true;
        __result = new AgentProximityMap.ProximityMapSearchStruct { LastFoundAgent = mock.NearbyAgent };
        return false;
    }

    private static bool AgentProximityMap_FindNext(Mission mission, ref AgentProximityMap.ProximityMapSearchStruct searchStruct)
    {
        if (!MockMission.ForShell(mission, out _)) return true;
        searchStruct.LastFoundAgent = null;
        return false;
    }

    // Adopting a routed puppet asks for a flee position, which normally uses the native scene.
    private static bool Mission_GetClosestFleePositionForAgent(Mission __instance, ref TaleWorlds.Engine.WorldPosition __result)
    {
        if (!MockMission.ForShell(__instance, out _)) return true;
        __result = TaleWorlds.Engine.WorldPosition.Invalid;
        return false;
    }

    private static bool Mission_OnAgentFleeing(Mission __instance, Agent agent)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        mock.AgentFleeingCalls++;
        mock.LastFleeingAgent = agent;
        for (int index = __instance.MissionBehaviors.Count - 1; index >= 0; index--)
            __instance.MissionBehaviors[index].OnAgentFleeing(agent);
        mock.LastFleeingFormation = agent.Formation;
        agent.OnFleeing();
        return false;
    }

    private static bool Mission_SpawnAgent(Mission __instance, AgentBuildData agentBuildData, ref Agent __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.SpawnAgent(agentBuildData);
        return false;
    }

    private static bool Mission_SpawnTroop(Mission __instance, IAgentOriginBase troopOrigin, bool isPlayerSide,
        ref Agent __result)
    {
        if (!MockMission.ForShell(__instance, out var mock) || !mock.SpawnTroopsOnTeams) return true;

        var playerSide = mock.PlayerTeam?.Side ?? BattleSideEnum.Attacker;
        var side = isPlayerSide ? playerSide : playerSide.GetOppositeSide();
        var team = side == BattleSideEnum.Attacker ? mock.AttackerTeam : mock.DefenderTeam;
        __result = mock.SpawnAgent(new AgentBuildData(troopOrigin).Team(team.Shell));
        return false;
    }

    // Returns ALL minted agents (active and not); Agent.IsActive resolves per agent via its mirror, so
    // consumers filtering on IsActive (e.g. the BR-110 budget) see the live subset.
    private static bool Mission_get_Agents(Mission __instance, ref TaleWorlds.MountAndBlade.Missions.AgentReadOnlyList __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = new TaleWorlds.MountAndBlade.Missions.AgentReadOnlyList(mock.Agents);
        return false;
    }

    private static bool Mission_get_AllAgents(Mission __instance, ref TaleWorlds.MountAndBlade.Missions.AgentReadOnlyList __result)
        => Mission_get_Agents(__instance, ref __result);

    private static bool Mission_get_InitialPlayerAgent(Mission __instance, ref Agent __result)
    {
        if (!MockMission.ForShell(__instance, out var mock) || !mock.TrackInitialPlayerAgent) return true;
        __result = mock.InitialPlayerAgent ?? __instance._initialPlayerAgent;
        return false;
    }

    private static bool MissionAgentHandler_SpawnLocationCharacters(
        MissionAgentHandler __instance,
        bool __runOriginal)
    {
        if (!TryActiveMock(out var mock) || !ReferenceEquals(__instance, mock.LocationAgentHandler))
            return true;

        if (__runOriginal)
        {
            mock.NativeLocationPopulationCalls++;
            mock.NativeLocationPopulation?.Invoke();
        }
        return false;
    }

    private static bool MissionAgentHandler_SpawnDefaultLocationCharacter(
        MissionAgentHandler __instance, LocationCharacter locationCharacter, bool __runOriginal, ref Agent __result)
    {
        if (!TryActiveMock(out var mock) || !ReferenceEquals(__instance, mock.LocationAgentHandler))
            return true;

        if (__runOriginal)
            __result = Mission.Current.SpawnAgent(locationCharacter.GetAgentBuildData().Controller(AgentControllerType.AI));
        return false;
    }

    private static bool LocationAnimalPopulation(bool __runOriginal)
    {
        if (!TryActiveMock(out var mock) || !mock.LocationPopulationBoundaryEnabled)
            return true;

        if (__runOriginal)
            mock.NativeLocationAnimalPopulationCalls++;
        return false;
    }

    private static bool Mission_get_MainAgent(Mission __instance, ref Agent __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.MainAgent;
        return false;
    }

    private static bool Mission_set_MainAgent(Mission __instance, Agent value)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        mock.MainAgent = value;
        return false;
    }

    private static bool Mission_FindAgentWithIndex(Mission __instance, int agentId, ref Agent __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.FindAgentWithIndex(agentId);
        return false;
    }

    private static bool Mission_get_Teams(Mission __instance, ref Mission.TeamCollection __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.Teams;
        return false;
    }

    private static bool Mission_get_AttackerTeam(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.AttackerTeam.Shell;
        return false;
    }

    private static bool Mission_get_DefenderTeam(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.DefenderTeam.Shell;
        return false;
    }

    private static bool Mission_get_AttackerAllyTeam(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.AttackerAllyTeam?.Shell;
        return false;
    }

    private static bool Mission_get_DefenderAllyTeam(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.DefenderAllyTeam?.Shell;
        return false;
    }

    // ResolveTeam only falls back to PlayerEnemyTeam for BattleSideEnum.None; map it to a real side team so the
    // shim never returns null.
    private static bool Mission_get_PlayerEnemyTeam(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.AttackerTeam.Shell;
        return false;
    }

    private static bool Mission_get_PlayerAllyTeam(Mission __instance, ref Team? __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.PlayerTeam?.Side switch
        {
            BattleSideEnum.Attacker => mock.AttackerAllyTeam?.Shell,
            BattleSideEnum.Defender => mock.DefenderAllyTeam?.Shell,
            _ => null
        };
        return false;
    }

    private static bool Mission_get_SceneName(Mission __instance, ref string __result)
    {
        if (!MockMission.ForShell(__instance, out _)) return true;
        __result = "mock-scene";
        return false;
    }

    private static bool Mission_get_PlayerTeam(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.PlayerTeam?.Shell;
        return false;
    }

    private static bool Mission_set_PlayerTeam(Mission __instance, Team value)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        mock.PlayerTeam = value != null && MockTeam.ForShell(value, out var team) ? team : null;
        return false;
    }

    private static bool MissionTeamCollection_Add(
        Mission.TeamCollection __instance,
        BattleSideEnum __0,
        ref Team __result)
    {
        if (!TryActiveMock(out var mock) || !ReferenceEquals(__instance, mock.Teams)) return true;
        __result = mock.AddTeam(__0);
        return false;
    }

    private static bool Team_get_Side(Team __instance, ref BattleSideEnum __result)
    {
        if (!MockTeam.ForShell(__instance, out var team)) return true;
        __result = team.Side;
        return false;
    }

    private static bool Team_get_IsValid(Team __instance, ref bool __result)
    {
        if (!MockTeam.ForShell(__instance, out _)) return true;
        __result = true;
        return false;
    }

    // Vanilla: the main agent when it is on this team, otherwise the first active hero, otherwise the first active agent.
    private static bool Team_get_Leader(Team __instance, ref Agent __result)
    {
        if (!MockTeam.ForShell(__instance, out _) || !TryActiveMock(out var mock)) return true;

        __result = null;
        if (mock.MainAgent != null && mock.MainAgent.Team == __instance)
        {
            __result = mock.MainAgent;
            return false;
        }
        foreach (var agent in mock.Agents)
        {
            if (!AgentMirror.TryGet(agent, out var mirror) || !mirror.IsActive || mirror.Team != __instance) continue;
            if (__result == null || mirror.Character?.IsHero == true) __result = agent;
            if (mirror.Character?.IsHero == true) break;
        }
        return false;
    }

    private static bool Team_get_ActiveAgents(Team __instance, ref MBReadOnlyList<Agent> __result)
    {
        if (!MockTeam.ForShell(__instance, out _) || !TryActiveMock(out var mock)) return true;

        var active = new MBList<Agent>();
        foreach (var agent in mock.Agents)
        {
            if (AgentMirror.TryGet(agent, out var mirror) && mirror.IsActive && mirror.Team == __instance)
                active.Add(agent);
        }
        __result = active;
        return false;
    }

    // ---- Agent shims ----
    private static bool Agent_get_Controller(Agent __instance, ref AgentControllerType __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Controller;
        return false;
    }

    private static bool Agent_set_Controller(Agent __instance, AgentControllerType value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        AgentControllerType oldController = m.Controller;
        if (value == oldController) return false;

        m.Controller = value;
        if (m.IsActive)
        {
            if (value == AgentControllerType.AI)
                __instance.AddComponent(new CommonAIComponent(__instance));
            else if (oldController == AgentControllerType.AI && __instance.CommonAIComponent != null)
                __instance.RemoveComponent(__instance.CommonAIComponent);
        }
        return false;
    }

    private static bool Agent_get_Health(Agent __instance, ref float __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Health;
        return false;
    }

    private static bool Agent_set_Health(Agent __instance, float value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.Health = value;
        return false;
    }

    private static bool Agent_get_Index(Agent __instance, ref int __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Index;
        return false;
    }

    private static bool Agent_get_Character(Agent __instance, ref BasicCharacterObject __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Character;
        return false;
    }

    private static bool BasicCharacterObject_GetStepSize(ref float __result)
    {
        if (!TryActiveMock(out _)) return true;
        __result = 0.5f;
        return false;
    }

    private static bool Agent_SetTeam(Agent __instance, Team team)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.Team = team;
        return false;
    }

    private static bool Agent_get_Team(Agent __instance, ref Team __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Team;
        return false;
    }

    private static bool Agent_get_Position(Agent __instance, ref Vec3 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Position;
        return false;
    }

    private static bool Agent_get_Equipment(Agent __instance, ref MissionEquipment __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.Equipment;
        return false;
    }

    private static bool Agent_get_SpawnEquipment(Agent __instance, ref Equipment __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.SpawnEquipment;
        return false;
    }

    private static bool Agent_get_BodyPropertiesValue(Agent __instance, ref BodyProperties __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.BodyProperties;
        return false;
    }

    private static bool Agent_get_ClothingColor1(Agent __instance, ref uint __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.ClothingColor1;
        return false;
    }

    private static bool Agent_get_ClothingColor2(Agent __instance, ref uint __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.ClothingColor2;
        return false;
    }

    private static bool Agent_get_CurrentlyUsedGameObject(Agent __instance, ref UsableMissionObject __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.CurrentlyUsedGameObject;
        return false;
    }

    private static bool Agent_UseGameObject(Agent __instance, UsableMissionObject usedObject)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.CurrentlyUsedGameObject = usedObject;
        return false;
    }

    private static bool Agent_StopUsingGameObject(Agent __instance)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.CurrentlyUsedGameObject = null;
        return false;
    }

    private static bool Agent_IsActive(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.IsActive;
        return false;
    }

    private static bool Agent_get_State(Agent __instance, ref AgentState __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.IsActive ? AgentState.Active : m.WasKilled ? AgentState.Killed : AgentState.Unconscious;
        return false;
    }

    private static bool Agent_CreateBloodBurstAtLimb(Agent __instance)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.BloodBurstCalls++;
        return false;
    }

    private static bool Agent_get_Name(Agent __instance, ref string __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Character?.StringId ?? "mock-agent";
        return false;
    }

    private static bool Agent_get_IsHuman(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.IsHuman;
        return false;
    }

    private static bool Agent_get_IsMount(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.IsMount;
        return false;
    }

    private static bool Agent_get_RiderAgent(Agent __instance, ref Agent __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.RiderAgent;
        return false;
    }

    private static bool CommonAIComponent_ctor(CommonAIComponent __instance, Agent agent)
    {
        if (!AgentMirror.TryGet(agent, out _)) return true;
        __instance.ReservedRiderAgentIndex = -1;
        return false;
    }

    private static bool Agent_GetCampaignAgentComponent(
        Agent __instance,
        ref CampaignAgentComponent __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.Components.OfType<CampaignAgentComponent>().FirstOrDefault();
        return false;
    }

    private static bool CampaignAgentComponent_CreateAgentNavigator(CampaignAgentComponent __instance)
    {
        return __instance?.Agent == null || !AgentMirror.TryGet(__instance.Agent, out _);
    }

    private static bool Agent_AddComponent(Agent __instance, AgentComponent agentComponent)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.Components.Add(agentComponent);
        if (agentComponent is CommonAIComponent commonAi)
            __instance.CommonAIComponent = commonAi;
        return false;
    }

    private static bool Agent_RemoveComponent(Agent __instance, AgentComponent agentComponent, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.Components.Remove(agentComponent);
        if (__result && ReferenceEquals(__instance.CommonAIComponent, agentComponent))
            __instance.CommonAIComponent = null;
        return false;
    }

    private static bool Agent_RegisterBlow(Agent __instance, Blow blow, ref AttackCollisionData collisionData, bool __runOriginal)
    {
        if (!AgentMirror.TryGet(__instance, out var victim)) return true;
        if (!__runOriginal) return false;
        if (TryActiveMock(out var registrationMock))
            registrationMock.LastRegisteredBlow = blow;

        // Model Mission.OnAgentHit's missile lookup: for a missile blow it indexes Mission._missilesDictionary
        // by blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex and throws KeyNotFound when that projectile is
        // not on this client (the live crash). A coop owner must clear the missile flag before re-applying a
        // routed blow — this reproduces / guards that bug class headlessly.
        if (blow.IsMissile && TryActiveMock(out var mock) && !mock.HasMissile(blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex))
            throw new KeyNotFoundException(
                $"Missile index {blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex} not in the mock mission's missile set (models Mission.OnAgentHit)");

        int affectorWeaponSlot = blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex;
        if (!blow.IsMissile
            && affectorWeaponSlot >= 0
            && TryActiveMock(out mock)
            && mock.FindAgentWithIndex(blow.OwnerId) is Agent affectorAgent
            && AgentMirror.TryGet(affectorAgent, out var affector)
            && affector.IsMount)
        {
            throw new NullReferenceException(
                "Mount has no equipment for Mission.OnAgentHit's affector weapon lookup");
        }

        registrationMock?.RegisteredBlow?.Invoke(__instance, blow);

        // Agent.HandleBlow ignores non-damaging blows and clamps damage under local death guards.
        if (blow.InflictedDamage <= 0) return false;
        Mission mission = victim.Mission;
        Agent blowAffector = blow.OwnerId != -1 ? mission.FindAgentWithIndex(blow.OwnerId) : null;
        // Models HandleBlow calling IsEnemyOf(attacker) for an AI victim in a formation, which throws for a blow with no owner agent.
        if (blowAffector == null && __instance.Controller == AgentControllerType.AI && __instance.Formation != null)
            throw new NullReferenceException("Agent.HandleBlow passed a null blow owner to Agent.IsEnemyOf");
        float damage = Math.Min(blow.InflictedDamage, victim.Health);
        if (__instance.CurrentMortalityState == Agent.MortalityState.Immortal
            || victim.Mission.DisableDying
            || Mission.Current.Mode == MissionMode.Conversation
            || Mission.Current.Mode == MissionMode.CutScene)
        {
            damage = 0f;
        }
        victim.Health = Math.Max(0f, victim.Health - damage);
        NativeAgentFields.SyncHealth(__instance, victim);
        if (TryActiveMock(out var activeMock)
            && activeMock.DismountRiderOnNextBlow)
        {
            activeMock.DismountRiderOnNextBlow = false;
            __instance.MountAgent = null;
        }
        if (!mission.DisableDying
            && Mission.Current.Mode != MissionMode.Conversation
            && Mission.Current.Mode != MissionMode.CutScene)
        {
            DispatchAgentHit(mission, __instance, blowAffector, blow, collisionData, damage);
        }
        if (victim.Health < 1f)
        {
            victim.Health = 0f;
            victim.IsActive = false;
            // The native death decides killed or unconscious; a replayed death takes the owner's result.
            AgentState removedState = AgentState.Killed;
            if (BattleSpawnGate.TryGetReplicatedDeathState(__instance, out var agentState))
                removedState = agentState;
            victim.WasKilled = removedState == AgentState.Killed;
            NativeAgentFields.SyncHealth(__instance, victim);
            NativeAgentFields.MarkRemoved(__instance, removedState);
            var removedBlow = new KillingBlow(blow, Vec3.Zero, Vec3.Zero, deathAction: -1, weaponItemKind: 0);
            if (victim.MountAgent != null && AgentMirror.TryGet(victim.MountAgent, out var horse) && horse.RiderAgent == __instance)
                horse.RiderAgent = null;
            victim.MountAgent = null;
            DispatchAgentRemoved(mission, __instance, blowAffector, removedState, removedBlow);
        }
        return false;
    }

    /// <summary>
    /// Models <c>Mission.OnAgentHit</c>, which <c>Agent.HandleBlow</c> runs before its death check: every mission
    /// behavior gets <c>OnAgentHit</c> then <c>OnScoreHit</c> for the blow. Agent components are not modeled.
    /// </summary>
    private static void DispatchAgentHit(
        Mission mission, Agent affectedAgent, Agent affectorAgent, Blow blow, AttackCollisionData collisionData, float damagedHp)
    {
        if (mission.MissionBehaviors.Count == 0) return;

        int slot = blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex;
        MissionWeapon affectorWeapon = MissionWeapon.Invalid;
        bool isSiegeEngineHit = false;
        float hitDistance = 0f;
        float shotDifficulty = -1f;
        if (blow.IsMissile)
        {
            var missile = mission._missilesDictionary[slot];
            affectorWeapon = missile.Weapon;
            isSiegeEngineHit = missile.MissionObjectToIgnore != null;
            hitDistance = (blow.GlobalPosition - blow.WeaponRecord.StartingPosition).Length;
            if (affectorAgent != null)
                shotDifficulty = mission.GetShootDifficulty(affectedAgent, affectorAgent, blow.VictimBodyPart == BoneBodyPartType.Head);
        }
        else if (affectorAgent != null && slot >= 0)
        {
            affectorWeapon = affectorAgent.Equipment[slot];
        }

        foreach (var behavior in mission.MissionBehaviors.ToList())
        {
            behavior.OnAgentHit(affectedAgent, affectorAgent, in affectorWeapon, in blow, in collisionData);
            behavior.OnScoreHit(affectedAgent, affectorAgent, affectorWeapon.CurrentUsageItem, false, isSiegeEngineHit,
                in blow, in collisionData, damagedHp, hitDistance, shotDifficulty);
        }
    }

    /// <summary>
    /// Models the behavior loops of the native death callback <c>Mission.OnAgentRemoved</c>. Its kill count, team
    /// deactivation and <c>Agent.OnRemove</c> (origin and components) are not modeled.
    /// </summary>
    private static void DispatchAgentRemoved(
        Mission mission, Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow killingBlow)
    {
        var behaviors = mission.MissionBehaviors.ToList();
        foreach (var behavior in behaviors)
            behavior.OnEarlyAgentRemoved(affectedAgent, affectorAgent, agentState, killingBlow);
        foreach (var behavior in behaviors)
            behavior.OnAgentRemoved(affectedAgent, affectorAgent, agentState, killingBlow);
    }

    private static bool Agent_get_Formation(Agent __instance, ref Formation __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Formation;
        return false;
    }

    private static bool Agent_set_Formation(Agent __instance, Formation value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.Formation = value;
        if (value != null && MockFormation.ForShell(value, out var mf)) mf.AddUnit(__instance);
        return false;
    }

    private static bool Agent_OnFleeing(Agent __instance)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.OnFleeingCalls++;
        __instance.Formation = null;
        return false;
    }

    private static bool Agent_get_IsPaused(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.IsAiPaused;
        return false;
    }

    private static bool Agent_SetIsAIPaused(Agent __instance, bool isPaused)
    {
        // No AI loop headless — mirror the pause state without dereferencing the native agent.
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.IsAiPaused = isPaused;
        return false;
    }

    private static bool Agent_SetAlarmState(Agent __instance, ref bool __result)
    {
        // No AI loop headless — accept ConvertPuppetToHostAi's AI wake-up without dereffing the native agent.
        if (!AgentMirror.TryGet(__instance, out _)) return true;
        __result = true;
        return false;
    }

    private static bool Agent_ResetEnemyCaches(Agent __instance)
    {
        return !AgentMirror.TryGet(__instance, out _);
    }

    // Headless agents are never hidden, so a mirrored agent always renders.
    private static bool Agent_GetRenderCheckEnabled(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out _)) return true;
        __result = true;
        return false;
    }

    private static bool Agent_FadeIn(Agent __instance)
    {
        // No visual loop headless — accept the call so freshly spawned (reinforcement) agents don't deref natives.
        return !AgentMirror.TryGet(__instance, out _);
    }

    private static bool Agent_get_Origin(Agent __instance, ref IAgentOriginBase __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Origin;
        return false;
    }

    private static bool Agent_get_MountAgent(Agent __instance, ref Agent __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MountAgent;
        return false;
    }

    private static bool Agent_FadeOut(Agent __instance, bool hideMount)
    {
        // A faded-out agent is gone: mirror it as inactive so despawn paths (retreat withdrawal) are assertable.
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.IsActive = false;
        // Native FadeOut(_, hideMount: true) fades the agent's mount along with it — model the cascade so the
        // registered-horse-spared-vs-unregistered-horse-cascaded death paths are assertable.
        if (hideMount && m.MountAgent != null && AgentMirror.TryGet(m.MountAgent, out var horse))
            horse.IsActive = false;
        return false;
    }

    private static bool Agent_get_HasMount(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MountAgent != null;
        return false;
    }

    // Keeps the horse's RiderAgent back-reference in step, like the engine does on mount/dismount.
    private static bool Agent_set_MountAgent(Agent __instance, Agent value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        if (m.MountAgent != null && AgentMirror.TryGet(m.MountAgent, out var oldHorse) && oldHorse.RiderAgent == __instance)
            oldHorse.RiderAgent = null;
        m.MountAgent = value;
        if (value != null && AgentMirror.TryGet(value, out var newHorse))
            newHorse.RiderAgent = __instance;
        return false;
    }

    private static bool Agent_MakeDead(Agent __instance, bool isKilled)
    {
        // A killed agent is gone: mirror it dead+inactive so death-broadcast paths are assertable.
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.Health = 0f;
        m.IsActive = false;
        m.WasKilled = isKilled;
        return false;
    }

    private static bool MBAnimation_GetActionCodeWithName(string __0, ref int __result)
    {
        const string prefix = "mock_action_";
        int gestureIndex = Array.IndexOf(MockOrderGestureNames, __0);
        if (gestureIndex >= 0)
            __result = FirstMockOrderGestureIndex + gestureIndex;
        else
            __result = __0 != null && __0.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(__0.AsSpan(prefix.Length), out int actionIndex)
                && actionIndex < FirstInvalidMockActionIndex
                && (actionIndex < FirstMockOrderGestureIndex ||
                    actionIndex >= FirstMockOrderGestureIndex + MockOrderGestureNames.Length)
                ? actionIndex : -1;
        return false;
    }

    private static bool AgentActionData_GetActionNameWithCode(int actionCode, ref string __result)
    {
        if (!TryActiveMock(out _)) return true;
        int gestureIndex = actionCode - FirstMockOrderGestureIndex;
        if (gestureIndex >= 0 && gestureIndex < MockOrderGestureNames.Length)
            __result = MockOrderGestureNames[gestureIndex];
        else
            __result = actionCode >= 0 && actionCode < FirstInvalidMockActionIndex ? $"mock_action_{actionCode}" : null;
        return false;
    }

    private static bool AgentActionData_GetCurrentActionSpeed(
        Agent agent,
        int channel,
        ref float __result)
    {
        if (!AgentMirror.TryGet(agent, out var mirror)) return true;
        mirror.GetCurrentActionSpeedCalls++;
        __result = channel == 0 ? mirror.Action0Speed : mirror.Action1Speed;
        return false;
    }

    private static bool MBGlobals_GetActionSet(ref MBActionSet __result)
    {
        if (!TryActiveMock(out _)) return true;
        __result = MBActionSet.GetActionSetWithIndex(0);
        return false;
    }

    private static bool MonsterExtensions_FillAnimationSystemData(ref AnimationSystemData __result)
    {
        if (!TryActiveMock(out _)) return true;
        __result = default;
        return false;
    }

    private static bool Agent_get_ActionSet(Agent __instance, ref MBActionSet __result)
    {
        if (!AgentMirror.TryGet(__instance, out _)) return true;
        __result = MBActionSet.GetActionSetWithIndex(0);
        return false;
    }

    private static bool Agent_SetActionSet(Agent __instance)
    {
        return !AgentMirror.TryGet(__instance, out _);
    }

    private static bool MBActionSet_GetActionAnimationDuration(ref float __result)
    {
        __result = 1f;
        return false;
    }

    private static bool Agent_get_Mission(Agent __instance, ref Mission __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.Mission;
        return false;
    }

    private static bool Agent_get_LookDirection(Agent __instance, ref Vec3 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.LookDirection;
        return false;
    }

    private static bool Agent_set_LookDirection(Agent __instance, Vec3 value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.ActionAndGuardCallOrder.Add("continuous-state");
        m.LookDirection = value;
        m.SetLookDirectionCalls++;
        if (m.ClearLocomotionFlagsOnContinuousStateWrite)
            m.MovementFlags &= ~Agent.MovementControlFlag.MoveMask;
        return false;
    }

    private static bool Agent_GetMovementDirection(Agent __instance, ref Vec2 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MovementDirection;
        return false;
    }

    private static bool Agent_SetMovementDirection(Agent __instance, Vec2 __0)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.ActionAndGuardCallOrder.Add("continuous-state");
        m.MovementDirection = __0;
        m.SetMovementDirectionCalls++;
        if (m.ClearLocomotionFlagsOnContinuousStateWrite)
            m.MovementFlags &= ~Agent.MovementControlFlag.MoveMask;
        return false;
    }

    private static bool Agent_TeleportToPosition(Agent __instance, Vec3 position)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;

        m.Position = position;
        m.TeleportToPositionCalls++;
        if (m.MountAgent != null && AgentMirror.TryGet(m.MountAgent, out var mount))
            mount.Position = position;
        if (m.RiderAgent != null && AgentMirror.TryGet(m.RiderAgent, out var rider))
        {
            rider.Position = position;
            rider.MovementDirection = rider.LookDirection.AsVec2;
        }
        return false;
    }

    private static bool Agent_get_MovementLockedState(
        Agent __instance,
        ref AgentMovementLockedState __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MovementLockedState;
        return false;
    }

    private static bool Agent_GetTargetPosition(Agent __instance, ref Vec2 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.LastTargetPosition;
        return false;
    }

    private static bool Agent_GetTargetDirection(Agent __instance, ref Vec3 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.LastTargetDirection;
        return false;
    }

    private static bool Agent_SetTargetAgent(Agent __instance, Agent agent)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.TargetAgent = agent;
        return false;
    }

    private static bool Agent_SetTargetPosition(Agent __instance, Vec2 value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.SetTargetPositionCalls++;
        m.MovementLockedState = AgentMovementLockedState.PositionLocked;
        m.LastTargetPosition = value;
        return false;
    }

    private static bool Agent_SetTargetPositionAndDirection(
        Agent __instance,
        ref Vec2 targetPosition,
        ref Vec3 targetDirection)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.SetTargetPositionAndDirectionCalls++;
        m.MovementLockedState = AgentMovementLockedState.FrameLocked;
        m.LastTargetPosition = targetPosition;
        m.LastTargetDirection = targetDirection;
        return false;
    }

    private static bool Agent_ClearTargetFrame(Agent __instance)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.ClearTargetFrameCalls++;
        m.MovementLockedState = AgentMovementLockedState.None;
        return false;
    }

    private static bool Agent_GetRealGlobalVelocity(Agent __instance, ref Vec3 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.RealGlobalVelocity;
        return false;
    }

    private static bool Agent_GetMaximumForwardUnlimitedSpeed(Agent __instance, ref float __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MaximumForwardUnlimitedSpeed;
        return false;
    }

    private static bool Agent_GetMaximumSpeedLimit(Agent __instance, ref float __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MaximumSpeedLimit;
        return false;
    }

    private static bool Agent_SetMaximumSpeedLimit(Agent __instance, float __0, bool __1)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.MaximumSpeedLimit = __0;
        m.LastMaximumSpeedLimitIsMultiplier = __1;
        m.SetMaximumSpeedLimitCalls++;
        return false;
    }

    private static bool Agent_SetWieldedItemIndexAsClient(
        Agent __instance, Agent.HandIndex __0, EquipmentIndex __1, int __4)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        if (__0 == Agent.HandIndex.MainHand)
        {
            mirror.PrimaryWieldedItemIndex = __1;
            if (__1 >= EquipmentIndex.WeaponItemBeginSlot && __1 < EquipmentIndex.NumAllWeaponSlots)
            {
                MissionWeapon weapon = mirror.Equipment[__1];
                weapon.CurrentUsageIndex = __4;
                mirror.Equipment[__1] = weapon;
            }
        }
        else
        {
            mirror.OffhandWieldedItemIndex = __1;
        }
        mirror.ActionAndGuardCallOrder.Add("wield");
        return false;
    }

    private static bool Agent_SetWeaponAmountInSlot(Agent __instance, EquipmentIndex __0, short __1, bool __2)
    {
        if (!__2) return true;
        return !TrySetMirroredWeaponAmount(__instance, __0, __1);
    }

    // Sets the slot's amount on the agent's mirror; false when the agent has no mirror.
    internal static bool TrySetMirroredWeaponAmount(Agent agent, EquipmentIndex slot, short amount)
    {
        if (!AgentMirror.TryGet(agent, out var mirror)) return false;
        var weapon = mirror.Equipment[slot];
        weapon.Amount = amount;
        mirror.Equipment[slot] = weapon;
        mirror.ActionAndGuardCallOrder.Add("ammo");
        return true;
    }

    private static bool Agent_GetPrimaryWieldedItemIndex(Agent __instance, ref EquipmentIndex __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.PrimaryWieldedItemIndex;
        return false;
    }

    private static bool Agent_GetOffhandWieldedItemIndex(Agent __instance, ref EquipmentIndex __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.OffhandWieldedItemIndex;
        return false;
    }

    private static bool Agent_get_MovementInputVector(Agent __instance, ref Vec2 __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.InputVector;
        return false;
    }

    private static bool Agent_set_MovementInputVector(Agent __instance, Vec2 value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.ActionAndGuardCallOrder.Add("continuous-state");
        m.InputVector = value;
        m.SetMovementInputCalls++;
        if (m.ClearLocomotionFlagsOnContinuousStateWrite)
            m.MovementFlags &= ~Agent.MovementControlFlag.MoveMask;
        return false;
    }

    private static bool Agent_AddAcceleration(Agent __instance, Vec3 __0)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.AddAccelerationCalls++;
        m.LastAcceleration = __0;
        return false;
    }

    private static bool Agent_GetIsLeftStance(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.IsLeftStance;
        return false;
    }

    private static bool Agent_GetCurrentAction(
        Agent __instance,
        int channelNo,
        ref ActionIndexCache __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = new ActionIndexCache(
            channelNo == 0 ? m.Action0Index : m.Action1Index);
        return false;
    }

    private static bool Agent_GetCurrentActionType(
        Agent __instance,
        int channelNo,
        ref Agent.ActionCodeType __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        if (channelNo == 0)
        {
            m.Action0TypeReads++;
            __result = m.Action0CodeType;
        }
        else
        {
            m.Action1TypeReads++;
            __result = m.Action1CodeType;
        }
        return false;
    }

    private static bool Agent_GetCurrentActionDirection(
        Agent __instance,
        int channelNo,
        ref Agent.UsageDirection __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        if (channelNo == 0)
        {
            __result = m.Action0Direction;
        }
        else
        {
            __result = m.Action1Direction;
        }
        return false;
    }

    private static bool Agent_GetCurrentActionStage(
        Agent __instance,
        int channelNo,
        ref Agent.ActionStage __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = channelNo == 0
            ? m.Action0Stage
            : m.Action1Stage;
        return false;
    }

    private static bool Agent_GetDefendMovementFlag(
        Agent __instance,
        ref Agent.MovementControlFlag __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.DefendMovementFlag;
        return false;
    }

    private static bool Agent_GetCurrentAnimationFlag(
        Agent __instance,
        int channelNo,
        ref AnimFlags __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = channelNo == 0 ? m.Action0Flags : m.Action1Flags;
        return false;
    }

    private static bool Agent_GetCurrentActionProgress(
        Agent __instance,
        int channelNo,
        ref float __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = channelNo == 0 ? m.Action0Progress : m.Action1Progress;
        return false;
    }

    private static bool Agent_SetCurrentActionProgress(
        Agent __instance,
        int channelNo,
        float progress)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.SetCurrentActionProgressCalls++;
        if (channelNo == 0)
            m.Action0Progress = progress;
        else
            m.Action1Progress = progress;
        return false;
    }

    private static bool Agent_SetCurrentActionSpeed(
        Agent __instance,
        int channelNo,
        float speed)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        if (channelNo == 0)
            m.Action0Speed = speed;
        else
            m.Action1Speed = speed;
        m.SetCurrentActionSpeedCalls++;
        return false;
    }

    private static bool Agent_SetActionChannel(
        Agent __instance,
        int channelNo,
        ref ActionIndexCache actionIndexCache,
        bool ignorePriority,
        AnimFlags additionalFlags,
        float actionSpeed,
        float blendInPeriod,
        float startProgress,
        bool forceFaceMorphRestart,
        ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.SetActionChannelCalls++;
        m.SetActionChannelIndices.Add(actionIndexCache.Index);
        m.ActionAndGuardCallOrder.Add("set-action");
        m.LastSetActionChannel = channelNo;
        m.LastSetActionIgnorePriority = ignorePriority;
        m.LastSetActionFlags = additionalFlags;
        m.LastSetActionBlendInPeriod = blendInPeriod;
        m.LastSetActionStartProgress = startProgress;
        m.LastSetActionForceFaceMorphRestart =
            forceFaceMorphRestart;
        __result =
            m.SetActionChannelResult
            && (!m.RejectSetActionChannelWithoutIgnorePriority
                || ignorePriority);
        if (!__result)
        {
            return false;
        }

        if (actionIndexCache == ActionIndexCache.act_none)
        {
            m.ClearRetainedNativeAction(channelNo);
        }

        if (m.AcceptedSetActionChannelDeferralsRemaining > 0)
        {
            m.AcceptedSetActionChannelDeferralsRemaining--;
            return false;
        }

        if (channelNo == 0)
        {
            m.Action0Index = actionIndexCache.Index;
            m.Action0Flags = additionalFlags;
            m.Action0Progress = startProgress;
            m.Action0Speed = actionSpeed;
            if (m.HasVisualSkeleton)
            {
                m.SkeletonAction0Index = actionIndexCache.Index;
                m.RawVisualAction0Index = -1;
                m.RawVisualAction0Progress = 0f;
            }
        }
        else
        {
            m.Action1Index = actionIndexCache.Index;
            m.Action1Flags = additionalFlags;
            m.Action1Progress = startProgress;
            m.Action1Speed = actionSpeed;
            if (m.HasVisualSkeleton)
            {
                m.SkeletonAction1Index = actionIndexCache.Index;
                m.RawVisualAction1Index = -1;
                m.RawVisualAction1Progress = 0f;
            }
        }

        return false;
    }

    private static bool Agent_get_MovementFlags(Agent __instance, ref Agent.MovementControlFlag __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.MovementFlags;
        return false;
    }

    private static bool Agent_set_MovementFlags(Agent __instance, Agent.MovementControlFlag value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.SetMovementFlagsCalls++;
        m.LastMovementFlagsWriteSequence = ++m.NativeStateWriteSequence;
        m.MovementFlags = value;
        return false;
    }

    private static bool Agent_get_EventControlFlags(Agent __instance, ref Agent.EventControlFlag __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.EventControlFlags;
        return false;
    }

    private static bool Agent_set_EventControlFlags(Agent __instance, Agent.EventControlFlag value)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.EventControlFlags = value;
        return false;
    }

    private static bool Agent_GetScriptedFlags(Agent __instance, ref Agent.AIScriptedFrameFlags __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.ScriptedFlags;
        return false;
    }

    private static bool Agent_SetScriptedFlags(Agent __instance, Agent.AIScriptedFrameFlags flags)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.ScriptedFlags = flags;
        return false;
    }

    private static bool Agent_get_CrouchMode(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.CrouchMode;
        return false;
    }

    private static bool Agent_IsInWater(Agent __instance, ref bool __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.IsInWater;
        return false;
    }

    private static bool Agent_get_CurrentGuardMode(Agent __instance, ref Agent.GuardMode __result)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        __result = m.GuardMode;
        return false;
    }

    private static bool Agent_SetWeaponGuard(Agent __instance, Agent.UsageDirection direction)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.SetWeaponGuardCalls++;
        m.LastWeaponGuardWriteSequence = ++m.NativeStateWriteSequence;
        m.ActionAndGuardCallOrder.Add("set-guard");
        m.LastSetWeaponGuardDirection = direction;
        if (m.SetWeaponGuardOverwritesDefendFlags)
        {
            Agent.MovementControlFlag defendFlags = direction switch
            {
                Agent.UsageDirection.AttackUp =>
                    Agent.MovementControlFlag.DefendUp,
                Agent.UsageDirection.AttackDown =>
                    Agent.MovementControlFlag.DefendDown,
                Agent.UsageDirection.AttackLeft =>
                    Agent.MovementControlFlag.DefendLeft,
                Agent.UsageDirection.AttackRight =>
                    Agent.MovementControlFlag.DefendRight,
                _ => Agent.MovementControlFlag.None
            };
            m.MovementFlags =
                (m.MovementFlags &
                    ~(Agent.MovementControlFlag.DefendBlock |
                      Agent.MovementControlFlag.DefendDirMask)) |
                Agent.MovementControlFlag.DefendBlock |
                defendFlags;
        }
        switch (direction)
        {
            case Agent.UsageDirection.AttackUp: m.GuardMode = Agent.GuardMode.Up; break;
            case Agent.UsageDirection.AttackDown: m.GuardMode = Agent.GuardMode.Down; break;
            case Agent.UsageDirection.AttackLeft: m.GuardMode = Agent.GuardMode.Left; break;
            case Agent.UsageDirection.AttackRight: m.GuardMode = Agent.GuardMode.Right; break;
        }
        return false;
    }

    private static bool Agent_ResetGuard(Agent __instance)
    {
        if (!AgentMirror.TryGet(__instance, out var m)) return true;
        m.ResetGuardCalls++;
        m.ActionAndGuardCallOrder.Add("reset-guard");
        m.GuardMode = Agent.GuardMode.None;
        return false;
    }

    private static bool Team_GetFormation(Team __instance, FormationClass __0, ref Formation __result)
    {
        if (!MockTeam.ForShell(__instance, out var team)) return true;
        __result = team.GetFormation(__0).Shell;
        return false;
    }

    private static bool Formation_SetControlledByAI(Formation __instance, bool __0)
    {
        if (!MockFormation.ForShell(__instance, out var f)) return true;
        f.IsAIControlled = __0;
        return false;
    }

    private static bool Formation_SetMovementOrder(Formation __instance, MovementOrder __0)
    {
        if (!MockFormation.ForShell(__instance, out var f)) return true;
        f.MovementOrderSet = true;
        f.Order = __0.OrderEnum;
        return false;
    }

    private static bool Formation_GetHashCode(Formation __instance, ref int __result)
    {
        if (!MockFormation.ForShell(__instance, out _)) return true;
        __result = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(__instance);
        return false;
    }

    private static bool Formation_Equals(Formation __instance, object __0, ref bool __result)
    {
        if (!MockFormation.ForShell(__instance, out _)) return true;
        __result = ReferenceEquals(__instance, __0);
        return false;
    }

    public void Dispose()
    {
        restoreProximityAgentApi?.Invoke();
        restoreProximityAgentApi = null;
        harmony.UnpatchAll(harmony.Id);
        ByContainer.Clear();
    }
}
