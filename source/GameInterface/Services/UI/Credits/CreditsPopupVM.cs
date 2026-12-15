using GameInterface.Localization;
using System;
using System.Collections.Generic;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.Credits;

/// <summary>
/// Backs the credits popup: a title above named sections (sponsors, supporters, contributors,
/// community) and a close button. Section names come from <see cref="CreditsRoster"/>.
/// </summary>
public class CreditsPopupVM : ViewModel
{
    internal static TextObject EmptySectionText => new TextObject("{=str_coop_credits_coming_soon}Coming soon");

    private readonly Action close;

    public CreditsPopupVM(Action close)
    {
        this.close = close ?? throw new ArgumentNullException(nameof(close));
    }

    public string TitleText => SharedTexts.Credits.ToString();
    public string SponsorsHeaderText => new TextObject("{=str_coop_credits_sponsors}Sponsors").ToString();
    public string SupportersHeaderText => new TextObject("{=str_coop_credits_supporters}Supporters").ToString();
    public string ContributorsHeaderText => new TextObject("{=str_coop_credits_contributors}Contributors").ToString();
    public string CommunityHeaderText => new TextObject("{=str_coop_credits_community}Community").ToString();
    public string SponsorsText => FormatNames(CreditsRoster.Sponsors);
    public string SupportersText => FormatNames(CreditsRoster.Supporters);
    public string ContributorsText => FormatNames(CreditsRoster.Contributors);
    public string CommunityText => FormatNames(CreditsRoster.Community);
    public string CloseButtonText => SharedTexts.Close.ToString();

    public void ActionClose()
    {
        close();
    }

    private static string FormatNames(IReadOnlyList<string> names)
    {
        return names.Count == 0 ? EmptySectionText.ToString() : string.Join("\n", names);
    }
}
