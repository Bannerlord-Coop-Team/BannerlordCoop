using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.HostingOptions;

/// <summary>
/// Provides the Coop Options binding that brings back a skipped hosting options popup
/// </summary>
public class HostingOptionsSection : CoopOptionsSectionVM
{
    private bool showPopup;

    public HostingOptionsSection(bool showPopup)
    {
        this.showPopup = showPopup;
    }

    public override string Id => HostingOptionsPreference.SectionId;
    public string ShowPopupText => new TextObject("{=str_coop_options_show_hosting_popup}Show {MENU_BUTTON} popup")
        .SetTextVariable("MENU_BUTTON", CoopMenuTexts.HostingOptions).ToString();

    [DataSourceProperty]
    public bool ShowPopup
    {
        get => showPopup;
        set
        {
            if (showPopup == value) return;

            showPopup = value;
            OnPropertyChanged(nameof(ShowPopup));
        }
    }

    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(
            tabId,
            Id,
            new HostingOptionsPreference { DoNotShowAgain = !showPopup });
    }
}
