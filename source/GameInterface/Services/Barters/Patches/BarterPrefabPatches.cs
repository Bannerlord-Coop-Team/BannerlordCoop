using Common;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using HarmonyLib;
using System.Xml;
using TaleWorlds.GauntletUI.Data;
using TaleWorlds.GauntletUI.PrefabSystem;

namespace GameInterface.Services.Barters.Patches;

[HarmonyPatch]
internal static class BarterPrefabPatches
{
    [HarmonyPatch(typeof(GauntletMovie), nameof(GauntletMovie.Load))]
    [HarmonyPrefix]
    public static void LoadMoviePrefix(string movieName, ref bool doNotUseGeneratedPrefabs)
    {
        if (movieName != "BarterScreen") return;
        if (!ContainerProvider.TryResolve<IPlayerPartyTradeContext>(out var trade)) return;

        // Load XML so the barter prefab edits below take effect, only for player trades because vanilla barters dont have the spouse, troop and ship bindings.
        if (trade.IsActive) doNotUseGeneratedPrefabs = true;
    }

    [HarmonyPatch(typeof(WidgetTemplate), nameof(WidgetTemplate.LoadFrom))]
    [HarmonyPrefix]
    public static void LoadTemplatePrefix(XmlNode node)
    {
        var isItemVisual = node.Name == "BarterItemVisualBrushWidget";
        var isHeaderToggle = node.Name == "PartyHeaderToggleWidget";
        if (!isItemVisual && !isHeaderToggle && node.Name != "ListPanel") return;
        if (!ContainerProvider.TryResolve<IPlayerPartyTradeContext>(out var trade)) return;

        // Other barter screens can also load XML when generated prefabs are unavailable, so only edit for player trades.
        if (!trade.IsActive) return;
        if (!ContainerProvider.TryResolve<IBarterPrefabEditor>(out var editor)) return;

        if (isItemVisual)
        {
            editor.AddSpousePortrait(node);
            if (ModInformation.IsNavalEnabled) editor.AddShipThumbnail(node);
            return;
        }

        if (isHeaderToggle)
        {
            editor.KeepCollapseIndicatorState(node);
            return;
        }

        editor.AddTroopColumn(node);
        if (ModInformation.IsNavalEnabled) editor.AddShipColumn(node);
    }
}
