using Common.Logging;
using GameInterface.Localization;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.Donate;
using Serilog;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.HostingOptions;

/// <summary>
/// Backs the hosting options popup: recommends the dedicated server and still offers dual-client hosting.
/// </summary>
public class HostingOptionsPopupVM : ViewModel
{
    private static readonly ILogger Logger = LogManager.GetLogger<HostingOptionsPopupVM>();

    public const string OptionsTabId = "Hosting";
    public const string OptionsSectionId = "HostingOptionsPopup";

    private readonly ICoopOptionsStore optionsStore;
    private readonly Action close;
    private readonly Action hostDualClient;

    private bool doNotShowAgain;

    public HostingOptionsPopupVM(ICoopOptionsStore optionsStore, Action close, Action hostDualClient)
    {
        this.optionsStore = optionsStore;
        this.close = close;
        this.hostDualClient = hostDualClient;
        doNotShowAgain = IsSkipped(optionsStore);
    }

    public string TitleText => CoopMenuTexts.HostingOptions.ToString();
    public string DedicatedServerText => new TextObject(
        "{=str_coop_hosting_dedicated_body}" +
        "We strongly recommend hosting with the dedicated server. It gives you and your friends the best performance and stability.\n\nVisit our website to get started:").ToString();
    public string WebsiteButtonText => "bannerlordcoop.com";
    public string DualClientText => new TextObject(
        "{=str_coop_hosting_dual_client_body}" +
        "Dual-client hosting is not recommended. It runs a second copy of the game on your computer as the server, which uses much more memory and processing power and can cause lag and crashes.").ToString();
    public string DualClientButtonText => new TextObject("{=str_coop_hosting_dual_client}Dual-Client Hosting").ToString();
    public string DoNotShowAgainText => new TextObject("{=str_coop_hosting_do_not_show_again}Do not show this again").ToString();
    public string BackButtonText => SharedTexts.Back.ToString();

    [DataSourceProperty]
    public bool DoNotShowAgain
    {
        get => doNotShowAgain;
        set
        {
            if (doNotShowAgain == value) return;

            doNotShowAgain = value;
            OnPropertyChangedWithValue(value, nameof(DoNotShowAgain));
            SavePreference();
        }
    }

    public static bool IsSkipped(ICoopOptionsStore optionsStore)
    {
        return optionsStore.LoadOrDefault().TryGetSection(
                   OptionsTabId, OptionsSectionId, out HostingOptionsPreference saved) &&
               saved.DoNotShowAgain;
    }

    public void ActionOpenWebsite() => CommunityLinks.OpenWebsite();

    public void ActionHostDualClient()
    {
        close();
        hostDualClient();
    }

    public void ActionBack() => close();

    private void SavePreference()
    {
        try
        {
            var options = optionsStore.LoadOrDefault();
            options.SetSection(
                OptionsTabId,
                OptionsSectionId,
                new HostingOptionsPreference { DoNotShowAgain = doNotShowAgain });
            optionsStore.Save(options);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Hosting options popup preference could not be saved");
        }
    }
}
