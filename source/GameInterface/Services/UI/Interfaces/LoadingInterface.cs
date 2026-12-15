using Common;
using GameInterface.Services.UI.Patches;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade.GauntletUI;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.Interfaces;

public interface ILoadingInterface : IGameAbstraction
{
    bool IsLoadingScreenAvailable { get; }
    void HideLoadingScreen();
    void ShowLoadingScreen();
    void ShowLoadingScreen(TextObject titleText, TextObject descriptionText = null);

    /// <summary>
    /// Safe from any thread: the text renders on the game thread.
    /// </summary>
    void SetLoadingMessage(TextObject titleText, TextObject descriptionText = null);
}

internal class LoadingInterface : ILoadingInterface
{
    private static TextObject GameModeText => new TextObject("{=str_coop_loading_game_mode}Coop");

    // Written by any thread and read on the game thread, so set and read together under the gate.
    private static readonly object messageGate = new object();
    private static TextObject currentTitleText;
    private static TextObject currentDescriptionText;

    private static readonly FieldInfo LoadingWindowViewModelField =
        AccessTools.Field(typeof(GauntletDefaultLoadingWindowManager), "_loadingWindowViewModel");

    public bool IsLoadingScreenAvailable => LoadingWindow.LoadingWindowManager != null;

    public void ShowLoadingScreen()
    {
        LoadingWindowPatches.ForceLoadingWindow = true;

        // Mark the window active even if no manager exists yet (e.g. mid state-transition),
        // so the engine re-enables it the next time the manager is (re)initialized.
        LoadingWindow.IsLoadingWindowActive = true;

        // Show it immediately if a manager is already present.
        LoadingWindow.EnableGlobalLoadingWindow();
    }

    public void ShowLoadingScreen(TextObject titleText, TextObject descriptionText = null)
    {
        ShowLoadingScreen();
        SetLoadingMessage(titleText, descriptionText);
    }

    public void SetLoadingMessage(TextObject titleText, TextObject descriptionText = null)
    {
        lock (messageGate)
        {
            currentTitleText = titleText;
            currentDescriptionText = descriptionText;
        }

        ApplyCurrentLoadingMessage();
    }

    internal static void ApplyCurrentLoadingMessage()
    {
        // The join flow sets messages from the network thread, and TextObjects must render on the game thread.
        GameThread.RunSafe(ApplyOnGameThread, context: nameof(ApplyCurrentLoadingMessage));
    }

    private static void ApplyOnGameThread()
    {
        TextObject title;
        TextObject description;
        lock (messageGate)
        {
            title = currentTitleText;
            description = currentDescriptionText;
        }

        var rendered = Render(title, description);
        if (rendered == null) return;

        var viewModel = GetLoadingWindowViewModel();
        if (viewModel == null) return;

        viewModel.GameModeText = GameModeText.ToString();
        viewModel.TitleText = rendered.Value.Title;
        viewModel.DescriptionText = rendered.Value.Description;
    }

    /// <summary>
    /// Renders the loading texts, or null when there is no message to show. Call on the game thread.
    /// </summary>
    internal static (string Title, string Description)? Render(TextObject title, TextObject description)
    {
        if (title == null && description == null) return null;

        return (title?.ToString() ?? string.Empty, description?.ToString() ?? string.Empty);
    }

    public void HideLoadingScreen()
    {
        LoadingWindowPatches.ForceLoadingWindow = false;
        lock (messageGate)
        {
            currentTitleText = null;
            currentDescriptionText = null;
        }

        LoadingWindow.DisableGlobalLoadingWindow();
    }

    private static LoadingWindowViewModel GetLoadingWindowViewModel()
    {
        if (LoadingWindow.LoadingWindowManager is not GauntletDefaultLoadingWindowManager manager)
        {
            return null;
        }

        return LoadingWindowViewModelField?.GetValue(manager) as LoadingWindowViewModel;
    }
}
