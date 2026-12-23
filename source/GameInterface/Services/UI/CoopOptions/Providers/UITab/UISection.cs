using Coop.Api.Messaging;
using System;
using TaleWorlds.MountAndBlade.ViewModelCollection.GameOptions;
using GameInterface.Services.UI.CoopOptions.Providers.BugReportTab;
using GameInterface.Services.UI.CoopOptions.Providers.BugReportTab.Sections;
using GameInterface.Services.UI.CoopOptions.Providers.ChatTab;
using GameInterface.Services.UI.CoopOptions.Providers.ChatTab.Sections;
using GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab;
using GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab.Sections;
using GameInterface.Services.UI.CoopOptions.Providers.MapTimeTab;
using GameInterface.Services.UI.CoopOptions.Providers.MapTimeTab.Sections;
using GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab;
using GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab.Sections;
using GameInterface.Services.UI.HostingOptions;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.UITab;

/// <summary>Edits grouped display settings while retaining their saved keys and notifications.</summary>
public sealed class UISection : CoopOptionsSectionVM, ICoopKeybindingSection
{
    private readonly IMessageBroker messageBroker;
    public event Action<KeyOptionVM> KeybindRequested;
    [DataSourceProperty] public PlayerListKeyVM PlayerListKey { get; }
    private bool nameplatesAvailable;
    public override string Id => "UISection";
    public string TitleText => new TextObject("{=str_coop_options_ui_title}Interface").ToString();
    public string DescriptionText => new TextObject("{=str_coop_options_ui_description}" +
        "Choose which interface elements appear while playing. Select Apply to save changes.").ToString();
    public string OverlaysText => new TextObject("{=str_coop_options_ui_visibility}Visibility").ToString();
    public string NameplatesText => new TextObject("{=str_coop_options_ui_player_nameplates}Player nameplates").ToString();
    public string PreviewText => new TextObject("{=str_coop_options_ui_preview}Preview").ToString();
    public string KillFeedDescriptionText => new TextObject("{=str_coop_options_ui_kill_feed_description}Your kills and your troops' kills use this color for all players.").ToString();
    [DataSourceProperty] public BugReportSection BugReport { get; }
    [DataSourceProperty] public ChatSection Chat { get; }
    [DataSourceProperty] public MapTimeSection MapTime { get; }
    [DataSourceProperty] public HostingOptionsSection Hosting { get; }
    [DataSourceProperty] public PlayerNameplatesSection Nameplates { get; }
    [DataSourceProperty] public KillFeedSection KillFeed { get; }

    [DataSourceProperty]
    public bool NameplatesAvailable
    {
        get => nameplatesAvailable;
        set
        {
            if (nameplatesAvailable == value) return;
            nameplatesAvailable = value;
            OnPropertyChanged(nameof(NameplatesAvailable));
        }
    }

    // Loads the existing display editors so saved preferences remain compatible.
    public UISection(CoopOptionsData options, IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
        PlayerListKey = new PlayerListKeyVM(UIOptionsTabProvider.GetPlayerListKey(options), key => KeybindRequested?.Invoke(key));
        BugReport = new BugReportSection(BugReportOptionsTabProvider.GetShowBugReportButtonOrDefault(options), messageBroker);
        Chat = new ChatSection(ChatOptionsTabProvider.GetShowChatOrDefault(options), messageBroker);
        MapTime = new MapTimeSection(MapTimeOptionsTabProvider.GetShowMapTimeInMissionsOrDefault(options));
        Hosting = new HostingOptionsSection(!HostingOptionsPopupVM.IsSkipped(options));
        Nameplates = new PlayerNameplatesSection(PlayerNameplatesOptionsTabProvider.GetDisplayModeOrDefault(options), messageBroker);
        KillFeed = new KillFeedSection(KillFeedOptionsTabProvider.GetKillFeedColorOrDefault(options), messageBroker);
    }

    // Saves to the original keys used by overlay services, excluding server-disabled nameplates.
    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(tabId, "PlayerList", new PlayerListSectionOptions { ToggleKey = PlayerListKey.CurrentKey.InputKey });
        BugReport.Apply(BugReportOptionsTabProvider.TabId, options);
        Chat.Apply(ChatOptionsTabProvider.TabId, options);
        MapTime.Apply(MapTimeOptionsTabProvider.TabId, options);
        Hosting.Apply(HostingOptionsPopupVM.OptionsTabId, options);
        KillFeed.Apply(KillFeedOptionsTabProvider.TabId, options);
        if (!NameplatesAvailable) return;
        Nameplates.Apply(PlayerNameplatesOptionsTabProvider.TabId, options);
    }

    // Notifies active overlays after the combined settings have been saved.
    public override void AfterApply()
    {
        PlayerListKey.Apply();
        messageBroker.Publish(this, new PlayerListKeySelected(PlayerListKey.CurrentKey.InputKey));
        BugReport.AfterApply();
        Chat.AfterApply();
        MapTime.AfterApply();
        Hosting.AfterApply();
        KillFeed.AfterApply();
        if (!NameplatesAvailable) return;
        Nameplates.AfterApply();
    }

    // Releases each nested editor when the options screen closes.
    public override void OnFinalize()
    {
        KeybindRequested = null;
        PlayerListKey.OnFinalize();
        BugReport.OnFinalize();
        Chat.OnFinalize();
        MapTime.OnFinalize();
        Hosting.OnFinalize();
        Nameplates.OnFinalize();
        KillFeed.OnFinalize();
        base.OnFinalize();
    }
}
