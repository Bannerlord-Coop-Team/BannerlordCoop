#if DEBUG
using Common.Messaging;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using Missions.Battles;
using Missions.Messages;
using NavalDLC.Missions.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Naval;

/// <summary>Observes successful replay without modifying its effects or return value.</summary>
[HarmonyPatch(typeof(NavalShipEngine), nameof(NavalShipEngine.ReplayWeaponShot))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponReplayProbePatch
{
    // Observe the call site so JIT inlining cannot bypass the replay sound count.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var sound = AccessTools.DeclaredMethod(typeof(SoundManager), nameof(SoundManager.StartOneShotEventWithIndex));
        var recordSound = AccessTools.DeclaredMethod(typeof(NavalWeaponReplayProbePatch), nameof(RecordReplaySound));
        var code = instructions.ToList();
        int call = code.FindIndex(instruction => instruction.Calls(sound));
        if (call < 0 || code.Count(instruction => instruction.Calls(sound)) != 1)
            throw new InvalidOperationException("Could not identify the ship weapon replay sound call.");

        code.Insert(call + 1, new CodeInstruction(OpCodes.Ldarg_1));
        code.Insert(call + 2, new CodeInstruction(OpCodes.Call, recordSound));
        return code;
    }

    private static void RecordReplaySound(MissionObject weapon) =>
        Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.ReplayFireSound(weapon);

    /// <summary>The completion event follows any fire animation emitted inside the replay call.</summary>
    private static void Postfix(MissionObject weapon, bool playLaunchEffects, bool __result)
    {
        if (__result) Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.Shot(weapon, playLaunchEffects);
    }
}

/// <summary>Observes the integer overload once, including calls routed from the string overload.</summary>
[HarmonyPatch(typeof(SynchedMissionObject), nameof(SynchedMissionObject.SetAnimationAtChannelSynched), new[] { typeof(int), typeof(int), typeof(float) })]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponAnimationProbePatch
{
    /// <summary>Records channel zero only after the animation call completes.</summary>
    private static void Postfix(SynchedMissionObject __instance, int animationIndex, int channelNo)
    {
        if (channelNo == 0) Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.Animation(__instance, animationIndex);
    }
}

/// <summary>Observes reload animations resumed by replicated state changes.</summary>
[HarmonyPatch(typeof(SynchedMissionObject), nameof(SynchedMissionObject.ResumeSkeletonAnimationSynched))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponResumeProbePatch
{
    /// <summary>Records the current channel so offline analysis can distinguish resume from a new animation.</summary>
    private static void Postfix(SynchedMissionObject __instance) => Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.Animation(__instance, null);
}
/// <summary>Observes replicated reload states after they have been applied to a copy.</summary>
[HarmonyPatch(typeof(NavalShipEngine), nameof(NavalShipEngine.ApplyWeaponState))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponStateProbePatch
{
    /// <summary>Records the received state without assigning the copy's simulator State.</summary>
    private static void Postfix(MissionObject weapon, BattleShipWeaponState state) =>
        Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.AppliedState(weapon, state);
}
/// <summary>Counts the authority's captured projectiles alongside successful replays.</summary>
[HarmonyPatch(typeof(BattleShipWeaponReplicator), "Handle_SiegeWeaponFired")]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponCaptureProbePatch
{
    private static void Postfix(MessagePayload<SiegeWeaponFired> payload)
    {
        if (payload.What?.Weapon != null)
            Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.CapturedShot(payload.What.Weapon);
    }
}

/// <summary>Counts actual one-shot sound calls, including calls made while muted.</summary>
[HarmonyPatch(typeof(SoundManager), nameof(SoundManager.StartOneShotEventWithIndex))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponSoundProbePatch
{
    private static void Postfix(int index, in Vec3 position) =>
        Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.FireSound(index, in position);
}

/// <summary>Records outgoing state construction. The benchmark also measures the actual serialized sends.</summary>
[HarmonyPatch(typeof(NetworkShipWeaponState), MethodType.Constructor,
    new[] { typeof(Guid), typeof(string), typeof(string), typeof(long), typeof(int), typeof(BattleShipWeaponState) })]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class NavalWeaponStateSendProbePatch
{
    private static void Postfix(NetworkShipWeaponState __instance) =>
        Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.SentState(__instance);
}

/// <summary>Measures native damage separately from condition packets that mirror the resulting HP.</summary>
[HarmonyPatch(typeof(MissionShip), nameof(MissionShip.DealDamage))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal static class NavalWeaponHullDamageProbePatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(MissionShip __instance, out float __state) => __state = __instance.HitPoints;

    private static void Postfix(MissionShip __instance, float rawDamage, float __state) =>
        Mission.Current?.GetMissionBehavior<NavalWeaponProbe>()?.HullDamage(__instance, __state, rawDamage);
}
#endif
