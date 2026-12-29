using Coop.Api.Messaging;
using GameInterface.Services.UI.Messages;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.BugReportTab.Sections;

/// <summary>Configures availability of the in-game bug-report menu option.</summary>
public class BugReportSection : CoopOptionsSectionVM
{
    internal static TextObject Title => new TextObject("{=str_coop_options_tab_bug_report}Bug Report");

    public const string SectionId = "BugReportButton";

    private readonly IMessageBroker messageBroker;
    private bool showBugReportButton;

    public BugReportSection(bool showBugReportButton, IMessageBroker messageBroker)
    {
        this.showBugReportButton = showBugReportButton;
        this.messageBroker = messageBroker;
    }

    public override string Id => SectionId;
    public string TitleText => Title.ToString();
    public string DescriptionText => new TextObject("{=str_coop_options_bug_report_description}Configure the co-op bug-report escape-menu option.").ToString();
    public string ShowBugReportButtonText => new TextObject("{=str_coop_options_show_bug_report_button}Show bug report menu option").ToString();

    [DataSourceProperty]
    public bool ShowBugReportButton
    {
        get => showBugReportButton;
        set
        {
            if (showBugReportButton == value) return;

            showBugReportButton = value;
            OnPropertyChanged(nameof(ShowBugReportButton));
        }
    }

    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(
            tabId,
            Id,
            new BugReportSectionOptions { ShowBugReportButton = showBugReportButton });
    }

    public override void AfterApply()
    {
        messageBroker.Publish(this, new BugReportVisibilitySelected(showBugReportButton));
    }
}
