using Coop.UI.LoadGameUI;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers.UITab;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.MountAndBlade.View;
using TaleWorlds.ScreenSystem;

namespace GameInterface.Services.UI.HostingOptions;

/// <summary>
/// Shows the hosting options popup as a focus layer over the current screen, or goes straight to
/// in-game hosting when the player chose not to see it again.
/// </summary>
public sealed class HostingOptionsPopupOverlay
{
    private readonly ScreenBase owner;
    private readonly ICoopOptionsStore optionsStore;
    private GauntletLayer gauntletLayer;

    private HostingOptionsPopupOverlay(ScreenBase owner, ICoopOptionsStore optionsStore)
    {
        this.owner = owner;
        this.optionsStore = optionsStore;
    }

    public static void ShowOrHost()
    {
        var optionsStore = new CoopOptionsStore();
        if (HostingOptionsPreference.IsSkipped(optionsStore.LoadOrDefault()))
        {
            OpenSavePicker();
            return;
        }

        if (ScreenManager.TopScreen is ScreenBase owner)
        {
            new HostingOptionsPopupOverlay(owner, optionsStore).Show();
        }
    }

    private static void OpenSavePicker()
    {
        ScreenManager.PushScreen(ViewCreatorManager.CreateScreenView<CoopLoadScreen>());
    }

    private void Show()
    {
        gauntletLayer = new GauntletLayer("HostingOptionsPopupUI", 200)
        {
            IsFocusLayer = true
        };
        owner.AddLayer(gauntletLayer);
        gauntletLayer.InputRestrictions.SetInputRestrictions();
        gauntletLayer.LoadMovie("HostingOptionsPopupUIMovie", new HostingOptionsPopupVM(optionsStore, Close, OpenSavePicker));
        ScreenManager.TrySetFocus(gauntletLayer);
    }

    private void Close()
    {
        if (gauntletLayer == null) return;

        gauntletLayer.IsFocusLayer = false;
        ScreenManager.TryLoseFocus(gauntletLayer);
        owner.RemoveLayer(gauntletLayer);
        gauntletLayer = null;
    }
}
