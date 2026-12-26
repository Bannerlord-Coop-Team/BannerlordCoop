using Common;
using HarmonyLib;
using SandBox.GauntletUI;

namespace GameInterface.Services.Party.Patches;

[HarmonyPatch]
internal class GauntletPartyScreenPatches
{
    [HarmonyPatch(typeof(GauntletPartyScreen), nameof(GauntletPartyScreen.OnResume))]
    [HarmonyPrefix]
    public static void OnResumePrefix(GauntletPartyScreen __instance)
    {
        if (ModInformation.IsServer) return;
        if (__instance._dataSource?.IsInConversation != true) return;

        // Vanilla only clears IsInConversation on resume, and the refresher can't reach the hidden rows during the talk, so rebuild them.
        var partyScreenLogic = __instance._partyState.PartyScreenLogic;
        if (ContainerProvider.TryResolve<IPartyScreenLockPreserver>(out var lockPreserver))
            lockPreserver.Reset(partyScreenLogic, () => partyScreenLogic.OnReset(false));
        else
            partyScreenLogic.OnReset(false);
    }
}
