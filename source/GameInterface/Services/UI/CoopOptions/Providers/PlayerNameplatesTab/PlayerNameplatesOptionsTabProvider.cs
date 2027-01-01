using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab;

/// <summary>Creates the client nameplate tab when the server permits it.</summary>
public class PlayerNameplatesOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "PlayerNameplatesTab";
    public static TextObject TabName => new TextObject("{=str_coop_options_tab_nameplates}Nameplates");

    public string Id => TabId;
    public bool IsAvailable(ModOptions modOptions) => modOptions.ShowPlayerNameplates;

    public CoopOptionsTabVM CreateTab(
        CoopOptionsData options,
        IMessageBroker messageBroker,
        Action<CoopOptionsTabVM> onSelect)
    {
        return new CoopOptionsTabVM(
            Id,
            TabName.ToString(),
            new CoopOptionsSectionVM[]
            {
                new PlayerNameplatesSection(GetDisplayModeOrDefault(options), messageBroker)
            },
            onSelect);
    }

    public static PlayerNameplatesDisplayMode GetDisplayModeOrDefault(CoopOptionsData options)
    {
        var sectionOptions = (options ?? new CoopOptionsData()).GetSectionOrDefault(
            TabId,
            PlayerNameplatesSection.SectionId,
            new PlayerNameplatesSectionOptions());
        return sectionOptions.GetDisplayModeOrDefault();
    }
}
