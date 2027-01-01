using Coop.Api.Messaging;
using GameInterface.Services.UI.Messages;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab.Sections;

/// <summary>Edits and publishes the client's local nameplate preference.</summary>
public class PlayerNameplatesSection : CoopOptionsSectionVM
{
    public const string SectionId = "PlayerNameplatesSection";

    private readonly IMessageBroker messageBroker;

    public PlayerNameplatesSection(PlayerNameplatesDisplayMode displayMode, IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
        DisplayModeSelector = new SelectorVM<SelectorItemVM>(
            new[]
            {
                new TextObject("{=str_coop_options_nameplates_always}Always").ToString(),
                new TextObject("{=str_coop_options_nameplates_hold_indicators}Hold Indicators").ToString(),
                new TextObject("{=str_coop_options_nameplates_never}Never").ToString(),
            },
            (int)displayMode,
            null);
    }

    public override string Id => SectionId;
    public string TitleText => new TextObject("{=str_coop_options_nameplates_title}Player Nameplates").ToString();
    public string DescriptionText => new TextObject("{=str_coop_options_nameplates_description}Show names above allied players in co-op missions.").ToString();
    public string DisplayModeText => new TextObject("{=str_coop_options_nameplates_display_mode}Display Mode").ToString();

    [DataSourceProperty]
    public SelectorVM<SelectorItemVM> DisplayModeSelector { get; }

    public PlayerNameplatesDisplayMode SelectedDisplayMode =>
        (PlayerNameplatesDisplayMode)DisplayModeSelector.SelectedIndex;

    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(
            tabId,
            Id,
            new PlayerNameplatesSectionOptions { DisplayMode = SelectedDisplayMode });
    }

    public override void AfterApply()
    {
        messageBroker.Publish(this, new PlayerNameplateVisibilitySelected(SelectedDisplayMode));
    }
}
