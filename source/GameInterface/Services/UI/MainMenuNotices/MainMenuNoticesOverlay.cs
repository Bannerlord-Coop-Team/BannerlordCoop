using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade.GauntletUI;
using TaleWorlds.ScreenSystem;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>Shows the notices card on the client's main menu.</summary>
public interface IMainMenuNoticesOverlay : IDisposable
{
    /// <summary>
    /// Runs every application tick on the game thread. Adds the card to the main menu screen, fills it once the
    /// notices are loaded, and advances it while the main menu is the top screen.
    /// </summary>
    void Tick(float dt);
}

/// <inheritdoc />
public class MainMenuNoticesOverlay : IMainMenuNoticesOverlay
{
    private const string MovieName = "CoopMainMenuNotices";
    private const int LayerOrder = 1;

    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticesOverlay>();

    private readonly IMainMenuNoticeSource source;
    private readonly IMainMenuNoticeCache cache;
    private readonly CancellationTokenSource disposed = new CancellationTokenSource();
    private Task<IReadOnlyList<MainMenuNotice>> loading;
    private ScreenBase screen;
    private GauntletLayer layer;
    private MainMenuNoticesVM dataSource;
    private bool noticesShown;
    private bool failed;

    public MainMenuNoticesOverlay(IMainMenuNoticeSource source, IMainMenuNoticeCache cache)
    {
        this.source = source;
        this.cache = cache;
    }

    public void Tick(float dt)
    {
        if (failed) return;

        try
        {
            if (screen != null && screen.IsFinalized) Release();
            if (ScreenManager.TopScreen is not GauntletInitialScreen mainMenu) return;
            if (screen != mainMenu) Attach(mainMenu);

            // Loaded once per game launch, off the game thread; later visits to the main menu reuse it.
            if (loading == null)
            {
                var token = disposed.Token;
                loading = Task.Run(() => source.LoadAsync(token), token);
            }
            if (!noticesShown && loading.IsCompleted)
            {
                noticesShown = true;
                dataSource.SetNotices(GetLoadedNotices());
            }

            dataSource.Tick(dt);
        }
        catch (Exception exception)
        {
            // The card is optional, so a layer, prefab or view model failure turns it off.
            // The texture provider logs image failures and leaves the slot blank.
            failed = true;
            Logger.Error(exception, "Main menu notices failed and were turned off");
            Release();
        }
    }

    public void Dispose()
    {
        disposed.Cancel();
        Release();
        disposed.Dispose();
    }

    private void Attach(ScreenBase mainMenu)
    {
        Release();
        dataSource = new MainMenuNoticesVM(cache.GetImagePath, OpenLink);
        layer = new GauntletLayer(MovieName, LayerOrder);
        // Mouse input reaches the card, while the full screen root stays click-through to the main menu.
        layer.InputRestrictions.SetInputRestrictions(isMouseVisible: true, mask: InputUsageMask.Mouse);
        layer.LoadMovie(MovieName, dataSource);
        mainMenu.AddLayer(layer);
        screen = mainMenu;
        noticesShown = false;
    }

    private void Release()
    {
        // A finalized screen already finalized its layers.
        if (screen != null && !screen.IsFinalized && layer != null) screen.RemoveLayer(layer);
        dataSource?.OnFinalize();
        screen = null;
        layer = null;
        dataSource = null;
    }

    private IReadOnlyList<MainMenuNotice> GetLoadedNotices()
    {
        if (loading.Status == TaskStatus.RanToCompletion) return loading.Result;

        if (loading.Exception != null) Logger.Error(loading.Exception, "Loading the main menu notices failed");
        return Array.Empty<MainMenuNotice>();
    }

    private static void OpenLink(Uri link)
    {
        try
        {
            Process.Start(link.AbsoluteUri);
        }
        catch (Exception exception)
        {
            Logger.Warning(exception, "Could not open main menu notice link {Url}", link);
        }
    }
}
