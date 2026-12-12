using Common.Messaging;
using GameInterface.Services.UI.CoopOptions.Providers.UITab;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Messages;
using GameInterface.Services.UI.CoopOptions.Providers;
using GameInterface.Services.UI.CoopOptions.Providers.NetworkTab;
using GameInterface.Services.UI.CoopOptions.Providers.VoiceTab;
using GameInterface.Services.UI.Donate;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions;

public class CoopOptionsVM : ViewModel
{
    private readonly ICoopOptionsStore optionsStore;
    private readonly IMessageBroker messageBroker;
    private readonly IReadOnlyList<ICoopOptionsTabProvider> tabProviders;
    private readonly Action close;

    private ModOptions modOptions;
    private CoopOptionsTabVM selectedTab;
    private bool finalized;

    public string MovieTextHeader => new TextObject("{=str_coop_options_header}Coop Options").ToString();
    public string ApplyButtonText => new TextObject("{=str_coop_options_apply}Apply").ToString();
    public string CommunityText => new TextObject("{=str_coop_common_join_community}Join the Community").ToString();
    public string CreditsButtonText => new TextObject("{=str_coop_common_credits}Credits").ToString();
    public string DonateButtonText => new TextObject("{=str_coop_common_donate}Donate").ToString();
    public string RentServerButtonText => new TextObject("{=str_coop_common_rent_server}Rent a Server").ToString();
    public string DiscordButtonText => new TextObject("{=str_coop_common_discord}Discord").ToString();

    public CoopOptionsVM(
        ICoopOptionsStore optionsStore,
        IMessageBroker messageBroker,
        IEnumerable<ICoopOptionsTabProvider> tabProviders,
        ModOptions modOptions,
        Action close)
    {
        if (optionsStore == null) throw new ArgumentNullException(nameof(optionsStore));
        if (messageBroker == null) throw new ArgumentNullException(nameof(messageBroker));
        if (tabProviders == null) throw new ArgumentNullException(nameof(tabProviders));
        if (close == null) throw new ArgumentNullException(nameof(close));

        this.optionsStore = optionsStore;
        this.messageBroker = messageBroker;
        this.tabProviders = tabProviders.ToArray();
        this.modOptions = modOptions;
        this.close = close;

        Tabs = new MBBindingList<CoopOptionsTabVM>();
        messageBroker.Subscribe<ModConfigApplied>(HandleModConfigApplied);
        InitializeTabs(optionsStore.LoadOrDefault());
    }

    [DataSourceProperty]
    public MBBindingList<CoopOptionsTabVM> Tabs { get; }

    [DataSourceProperty]
    public CoopOptionsTabVM SelectedTab
    {
        get => selectedTab;
        private set
        {
            if (selectedTab == value) return;

            selectedTab = value;
            OnPropertyChanged(nameof(SelectedTab));
            OnPropertyChanged(nameof(IsApplyButtonVisible));
        }
    }

    [DataSourceProperty]
    public bool IsApplyButtonVisible => SelectedTab?.CanApply == true;

    [DataSourceProperty]
    public CoopOptionsTabVM NetworkTab { get; set; }

    [DataSourceProperty]
    public CoopOptionsTabVM UITab { get; set; }

    [DataSourceProperty]
    public CoopOptionsTabVM VoiceTab { get; set; }

    public void ActionApply()
    {
        var tab = SelectedTab;
        if (tab?.CanApply != true) return;

        string message = new TextObject("{=str_coop_options_apply_succeeded}Coop options successfully updated.").ToString();

        try
        {
            var options = optionsStore.LoadOrDefault();
            tab.Apply(options);
            optionsStore.Save(options);

            tab.AfterApply();
        }
        catch
        {
            message = new TextObject("{=str_coop_options_apply_failed}Coop options unsuccessfully updated.").ToString();
        }

        InformationManager.DisplayMessage(new InformationMessage(message));
    }

    public void ActionCancel()
    {
        close();
    }

    public void ActionDonate() => CommunityLinks.ShowDonatePopup();

    public void ActionCredits() => CommunityLinks.ShowCreditsPopup();

    // Opens the Patreon checkout for the tier that includes a rented server.
    public void ActionRentServer() => CommunityLinks.OpenRentServer();

    public void ActionDiscord() => CommunityLinks.OpenDiscord();

    public override void OnFinalize()
    {
        if (finalized) return;
        finalized = true;
        messageBroker.Unsubscribe<ModConfigApplied>(HandleModConfigApplied);
        foreach (var tab in Tabs)
            tab.OnFinalize();
        base.OnFinalize();
    }

    private void InitializeTabs(CoopOptionsData options)
    {
        SynchronizeTabs(options);
        if (Tabs.Count > 0)
            SelectTab(Tabs[0]);
    }

    private void HandleModConfigApplied(MessagePayload<ModConfigApplied> payload)
    {
        modOptions = payload.What.ModOptions;
        SynchronizeTabs(optionsStore.LoadOrDefault());
    }

    private void SynchronizeTabs(CoopOptionsData options)
    {
        foreach (var provider in tabProviders)
        {
            var existingTab = Tabs.FirstOrDefault(tab => tab.Id == provider.Id);
            if (!provider.IsAvailable(modOptions))
            {
                if (existingTab != null) RemoveTab(existingTab);
                continue;
            }

            if (existingTab != null) continue;

            var tab = provider.CreateTab(options, messageBroker, SelectTab);
            Tabs.Add(tab);
            SetTabReference(tab.Id, tab);
        }

        if (UITab?.Sections.FirstOrDefault() is UISection uiSection)
            uiSection.NameplatesAvailable = modOptions.ShowPlayerNameplates;

        if (SelectedTab == null && Tabs.Count > 0)
            SelectTab(Tabs[0]);
    }

    private void RemoveTab(CoopOptionsTabVM tab)
    {
        if (SelectedTab == tab)
        {
            tab.IsSelected = false;
            SelectedTab = null;
        }

        Tabs.Remove(tab);
        SetTabReference(tab.Id, null);
        tab.OnFinalize();
    }

    private void SetTabReference(string tabId, CoopOptionsTabVM tab)
    {
        if (tabId == UIOptionsTabProvider.TabId)
        {
            UITab = tab;
            OnPropertyChanged(nameof(UITab));
        }
        else if (tabId == VoiceOptionsTabProvider.TabId)
        {
            VoiceTab = tab;
            OnPropertyChanged(nameof(VoiceTab));
        }
        else if (tabId == NetworkOptionsTabProvider.TabId)
        {
            NetworkTab = tab;
            OnPropertyChanged(nameof(NetworkTab));
        }
    }

    private void SelectTab(CoopOptionsTabVM tab)
    {
        if (tab == null || SelectedTab == tab) return;

        if (SelectedTab != null)
            SelectedTab.IsSelected = false;

        SelectedTab = tab;
        SelectedTab.IsSelected = true;
    }
}
