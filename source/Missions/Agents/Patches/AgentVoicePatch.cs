using Common.Util;
using GameInterface;
using HarmonyLib;
using Missions.Agents.Handlers;
using Missions.Agents.Messages;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>
/// Lets the per-mission handler replace a local order voice before native FMOD randomizes it.
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.MakeVoice), new[]
{
    typeof(SkinVoiceManager.SkinVoiceType),
    typeof(SkinVoiceManager.CombatVoiceNetworkPredictionType)
})]
[HarmonyPatchCategory(MissionModule.AgentVoicePatchCategory)]
internal static class AgentVoicePatch
{
    [HarmonyPrefix]
    private static bool Prefix(Agent __instance, SkinVoiceManager.SkinVoiceType voiceType)
    {
        if (AllowedThread.IsThisThreadAllowed() ||
            !ContainerProvider.TryResolve<IOrderVoiceContext>(out var context) || !context.IsActive)
            return true;

        if (context.TryCaptureVoice(__instance, voiceType.TypeID)) return false;

        var voice = new AgentVoicePlayed(__instance, voiceType.TypeID);
        context.PublishVoice(__instance, voice);
        return !voice.Handled;
    }
}
