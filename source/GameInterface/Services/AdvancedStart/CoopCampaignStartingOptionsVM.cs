using SandBox.ViewModelCollection.CampaignStartingOptions;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using StartOptions = SandBox.AdvancedStartOptions.AdvancedStartOptions;

namespace GameInterface.Services.AdvancedStart;

/// <summary>
/// Vanilla's starting options view model with its cards and buttons worded for joining a co-op server:
/// whichever button sends the hero to the server reads "Join Coop" (str_coop_advanced_start_join).
/// When the host switched the default start off, it opens on the options and Back leaves.
/// </summary>
internal sealed class CoopCampaignStartingOptionsVM : CampaignStartingOptionsVM
{
    // Also the review stage's button text, so both buttons that send the hero read the same.
    internal static string JoinLabel => GameTexts.FindText("str_coop_advanced_start_join").ToString();
    internal const string NextLabel = "{=Rvr1bcu8}Next";

    private readonly bool openOnOptions;

    // Opening on the options skips the default start card, which joins with the default start whatever the host allows.
    public CoopCampaignStartingOptionsVM(StartOptions startOptions, Action<StartOptions> onConfirm, Action onClose,
        bool openOnOptions)
        : base(startOptions, onConfirm, onClose)
    {
        this.openOnOptions = openOnOptions;
        IsASOShown = openOnOptions;
        PropertyChangedWithBoolValue += HandleBoolPropertyChanged;
    }

    public override void RefreshValues()
    {
        base.RefreshValues();
        DefaultStartDescription = GameTexts.FindText("str_coop_advanced_start_default_description").ToString();
        AdvancedStartDescription = GameTexts.FindText("str_coop_advanced_start_options_description").ToString();
        AdvancedStartSecondaryDescription = GameTexts.FindText("str_coop_advanced_start_options_note").ToString();
        StartGameLabel = JoinLabel;
        RefreshConfirmLabel();
    }

    public override void OnFinalize()
    {
        PropertyChangedWithBoolValue -= HandleBoolPropertyChanged;
        base.OnFinalize();
    }

    // Back from the options would show the cards, so it asks to leave instead. Gauntlet looks commands up on this type
    // first, so the Back button runs this one too.
    public new void ExecuteCancel()
    {
        if (openOnOptions && IsASOShown)
            ExecuteClose();
        else
            base.ExecuteCancel();
    }

    private void HandleBoolPropertyChanged(object sender, PropertyChangedWithBoolValueEventArgs e)
    {
        if (e.PropertyName == nameof(IsDefaultStartSelected) || e.PropertyName == nameof(IsAdvancedStartSelected))
            RefreshConfirmLabel();
    }

    // The card screen's confirm joins straight away with the default start, and opens the options with the advanced one.
    private void RefreshConfirmLabel()
    {
        if (IsDefaultStartSelected)
            ConfirmLabel = JoinLabel;
        else if (IsAdvancedStartSelected)
            ConfirmLabel = new TextObject(NextLabel).ToString();
    }
}
