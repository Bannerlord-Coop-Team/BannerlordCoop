using Common.Logging;
using GameInterface.Services.MapEvents.Interfaces;
using HarmonyLib;
using Serilog;
using System;
using TaleWorlds.CampaignSystem.Encounters;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// A field battle can run native loot on the client before the server's results arrive.
/// Release other players' heroes and companions first because the conversation for another
/// clan's companion never frees them and would reopen every update.
/// </summary>
[HarmonyPatch(typeof(PlayerEncounter))]
internal class FreeOrCapturePrisonerHeroesPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<FreeOrCapturePrisonerHeroesPatch>();

    [HarmonyPatch(nameof(PlayerEncounter.DoFreeOrCapturePrisonerHeroes))]
    [HarmonyPrefix]
    private static void Prefix(PlayerEncounter __instance)
    {
        if (!ContainerProvider.TryResolve<IPlayerEncounterInterface>(out var playerEncounterInterface)) return;

        try
        {
            playerEncounterInterface.ReleaseHeroesWithoutConversation(__instance);
        }
        catch (Exception e)
        {
            // This runs every update, so fall back to native rather than throwing each frame.
            Logger.Error(e, "Failed to release heroes before the free prisoner conversation");
        }
    }
}
