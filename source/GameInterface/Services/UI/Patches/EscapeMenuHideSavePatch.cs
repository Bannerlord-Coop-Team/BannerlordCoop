using Common;
using Common.Network;
using GameInterface.Services.Save.Messages;
using HarmonyLib;
using SandBox.View.Map;
using System;
using System.Collections.Generic;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade.ViewModelCollection.EscapeMenu;

namespace GameInterface.Services.UI.Patches
{
    /// <summary>
    /// Replaces local save and load actions with a request to save the campaign on the server.
    /// </summary>
    [HarmonyPatch(typeof(MapScreen), "GetEscapeMenuItems")]
    internal class EscapeMenuHideSavePatch
    {
        private static readonly TextObject SaveText = new TextObject("{=bV75iwKa}Save");
        private static readonly TextObject[] HiddenButtonTexts =
        {
            new TextObject("{=e0KdfaNe}Save As"),
            new TextObject("{=9NuttOBC}Load"),
            new TextObject("{=AbEh2y8o}Save And Exit"),
        };

        [HarmonyPostfix]
        static void ReplaceSaveButtons(MapScreen __instance, List<EscapeMenuItemVM> __result)
        {
            if (!ModInformation.IsClient) return;

            // Matched by text since Invite Friends is optional and inserted before these entries, so their indices vary
            foreach (var buttonText in HiddenButtonTexts)
            {
                string actionText = buttonText.ToString();
                __result.RemoveAll(item => item.ActionText == actionText);
            }

            int saveIndex = __result.FindIndex(item => item.ActionText == SaveText.ToString());
            if (saveIndex < 0) return;
            if (!ContainerProvider.TryResolve<INetwork>(out var network))
            {
                __result.RemoveAt(saveIndex);
                return;
            }

            __result[saveIndex] = new EscapeMenuItemVM(
                new TextObject("Save campaign"),
                _ =>
                {
                    __instance.OnEscapeMenuToggled(false);
                    network.SendAll(new NetworkRequestCampaignSave());
                },
                identifier: null,
                getIsDisabledAndReason: () => new Tuple<bool, TextObject>(false, null),
                isPositiveBehaviored: false);
        }
    }
}
