using Common.Logging;
using Common.Messaging;
using GameInterface.Services.GameDebug.Commands;
using GameInterface.Services.GameDebug.Interfaces;
using GameInterface.Services.GameDebug.Messages;
using HarmonyLib;
using Serilog;
using System;
using TaleworldGameState = TaleWorlds.Core.GameState;
using TaleworldCharacterCreationState = TaleWorlds.CampaignSystem.CharacterCreationContent.CharacterCreationState;

namespace GameInterface.Services.GameDebug.Patches;

// Only skip for debugging
[HarmonyPatch(typeof(TaleworldGameState))]
internal class CharacterCreationIntroPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<CharacterCreationIntroPatch>();

    [HarmonyPostfix]
    [HarmonyPatch("OnActivate")]
    private static void OnActivate(ref TaleworldGameState __instance)
    {
        Logger.Information("Game State is changing to {state}", __instance.GetType().Name);

        // DEBUG automation must only run after the real character-creation state activates.
        // GameLoadingState and MapState also activate during ordinary joins.
        if (IsCharacterCreationState(__instance.GetType()))
        {
            MessageBroker.Instance.Publish(__instance, new CharacterCreationStarted());
        }

#if DEBUG
        bool inIntro = DebugCharacterCreationInterface.InCharacterCreationIntro();
        if (CharacterCreationDebugCommands.SkipEnabled && ShouldAutomate(inIntro, __instance.GetType()))
        {
            // The DEBUG fast path previously depended on the lifecycle event above. Keep the
            // automation behavior without misreporting unrelated game-state transitions as
            // character creation.
            if (ContainerProvider.TryResolve<IDebugCharacterCreationInterface>(out var characterCreationInterface))
            {
                characterCreationInterface.SkipCharacterCreation();
            }

            if (inIntro && VideoPlayerViewPatch.CurrentVideoPlayerView != null)
            {
                VideoPlayerViewPatch.CurrentVideoPlayerView?.StopVideo();
                VideoPlayerViewPatch.CurrentVideoPlayerView = null;
            }
        }
#endif
    }

    // A mod can skip the campaign intro video and open character creation directly, so the DEBUG
    // automation runs from either entry.
    internal static bool ShouldAutomate(bool inCharacterCreationIntro, Type activatedStateType) =>
        inCharacterCreationIntro || IsCharacterCreationState(activatedStateType);

    internal static bool IsCharacterCreationState(Type stateType) =>
        typeof(TaleworldCharacterCreationState).IsAssignableFrom(stateType);
}
