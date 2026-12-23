using Common.Logging;
using GameInterface.Localization;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers.UITab;
using GameInterface.Services.UI.Donate;
using Serilog;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.HostingOptions;

/// <summary>
/// Backs the hosting options popup: offers server rental and the dedicated server first, and in-game hosting as a fallback.
/// </summary>
public class HostingOptionsPopupVM : ViewModel
{
    private static readonly ILogger Logger = LogManager.GetLogger<HostingOptionsPopupVM>();

    private readonly ICoopOptionsStore optionsStore;
    private readonly Action close;
    private readonly Action hostInGame;

    private bool doNotShowAgain;

    public HostingOptionsPopupVM(ICoopOptionsStore optionsStore, Action close, Action hostInGame)
    {
        this.optionsStore = optionsStore;
        this.close = close;
        this.hostInGame = hostInGame;
    }

    public string TitleText => CoopMenuTexts.HostingOptions.ToString();
    public string RentalTitleText => new TextObject("{=str_coop_hosting_rental_title}Server Rental").ToString();
    public string RentalText => new TextObject(
        "{=str_coop_hosting_rental_body}Rent a server to run. Friends can play even when your PC is off.").ToString();
    public string RentalButtonText => CoopMenuTexts.RentServer.ToString();
    public string DedicatedTitleText => new TextObject("{=str_coop_hosting_dedicated_title}Dedicated Server").ToString();
    public string DedicatedText => new TextObject(
        "{=str_coop_hosting_dedicated_body}Run the server yourself, separately from the game, for better performance and stability.").ToString();
    public string DedicatedButtonText => new TextObject("{=str_coop_hosting_dedicated_button}Download Server").ToString();
    public string InGameTitleText => new TextObject("{=str_coop_hosting_in_game_title}In-Game Hosting (not recommended)").ToString();
    public string InGameText => new TextObject(
        "{=str_coop_hosting_in_game_body}" +
        "Runs a second copy of the game on your PC. This uses more memory and can cause lag or crashes.").ToString();
    public string InGameButtonText => new TextObject("{=str_coop_hosting_in_game_button}Use Game as Host").ToString();
    public string DoNotShowAgainText => new TextObject(
        "{=str_coop_hosting_do_not_show_again}Do not show this again. {MENU_BUTTON} will go straight to in-game hosting.")
        .SetTextVariable("MENU_BUTTON", CoopMenuTexts.HostingOptions).ToString();
    public string BackButtonText => SharedTexts.Back.ToString();

    [DataSourceProperty]
    public bool DoNotShowAgain
    {
        get => doNotShowAgain;
        set
        {
            if (doNotShowAgain == value)
            {
                return;
            }

            doNotShowAgain = value;
            OnPropertyChangedWithValue(value, nameof(DoNotShowAgain));
        }
    }

    public void ActionRentServer() => CommunityLinks.OpenServerHosting();

    public void ActionDownloadServer() => CommunityLinks.OpenServerGuide();

    public void ActionHostInGame()
    {
        if (doNotShowAgain)
        {
            SaveSkipPreference();
        }

        close();
        hostInGame();
    }

    public void ActionBack() => close();

    private void SaveSkipPreference()
    {
        try
        {
            var options = optionsStore.LoadOrDefault();
            options.SetSection(
                HostingOptionsPreference.TabId,
                HostingOptionsPreference.SectionId,
                new HostingOptionsPreference { DoNotShowAgain = true });
            optionsStore.Save(options);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Hosting options popup preference could not be saved");
        }
    }
}
