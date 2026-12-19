using TaleWorlds.Localization;
using Coop.Api.Messaging;
using GameInterface.Services.UI;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers;
using GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab;
using GameInterface.Services.UI.Messages;
using TaleWorlds.Library;

namespace GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab.Sections;

public class KillFeedSection : CoopOptionsSectionVM
{
    internal static TextObject Title => new TextObject("{=str_coop_options_tab_kill_feed}Kill-feed Color");

    public const string SectionId = "KillFeedSection";

    private readonly IMessageBroker messageBroker;

    private PlayerKillFeedColor killFeedColor;

    public KillFeedSection(PlayerKillFeedColor killFeedColor, IMessageBroker messageBroker)
    {
        this.killFeedColor = killFeedColor;
        this.messageBroker = messageBroker;
    }

    public override string Id => SectionId;

    public string TitleText => Title.ToString();
    public string DescriptionText => new TextObject("{=str_coop_options_kill_feed_description}Kills from you and your own troops will show this color in the kill-feed to all players").ToString();
    public string KillFeedColorRedText => new TextObject("{=str_coop_options_color_red}Red").ToString();
    public string KillFeedColorGreenText => new TextObject("{=str_coop_options_color_green}Green").ToString();
    public string KillFeedColorBlueText => new TextObject("{=str_coop_options_color_blue}Blue").ToString();

    [DataSourceProperty]
    public int KillFeedColorRed
    {
        get => killFeedColor.Red;
        set => ApplyKillFeedColor(PlayerKillFeedColor.Clamp(value, killFeedColor.Green, killFeedColor.Blue));
    }

    [DataSourceProperty]
    public int KillFeedColorGreen
    {
        get => killFeedColor.Green;
        set => ApplyKillFeedColor(PlayerKillFeedColor.Clamp(killFeedColor.Red, value, killFeedColor.Blue));
    }

    [DataSourceProperty]
    public int KillFeedColorBlue
    {
        get => killFeedColor.Blue;
        set => ApplyKillFeedColor(PlayerKillFeedColor.Clamp(killFeedColor.Red, killFeedColor.Green, value));
    }

    [DataSourceProperty]
    public string KillFeedPreviewColorString => killFeedColor.ToColorString();

    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(tabId, Id, KillFeedSectionOptions.FromColor(killFeedColor));
    }

    public override void AfterApply()
    {
        messageBroker.Publish(this, new PlayerKillFeedColorSelected(killFeedColor));
    }

    private void ApplyKillFeedColor(PlayerKillFeedColor color)
    {
        if (killFeedColor.Equals(color)) return;

        killFeedColor = color;
        OnPropertyChanged(nameof(KillFeedColorRed));
        OnPropertyChanged(nameof(KillFeedColorGreen));
        OnPropertyChanged(nameof(KillFeedColorBlue));
        OnPropertyChanged(nameof(KillFeedPreviewColorString));
    }
}
