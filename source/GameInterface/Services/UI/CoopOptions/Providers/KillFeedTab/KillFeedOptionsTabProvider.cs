using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.UI;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers;
using GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab;

public class KillFeedOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "KillFeedTab";
    public static TextObject TabName => KillFeedSection.Title;

    public string Id => TabId;
    public bool IsAvailable(ModOptions modOptions) => true;

    public CoopOptionsTabVM CreateTab(CoopOptionsData options, IMessageBroker messageBroker, Action<CoopOptionsTabVM> onSelect)
    {
        return new CoopOptionsTabVM(
            Id,
            TabName.ToString(),
            new CoopOptionsSectionVM[]
            {
                new KillFeedSection(GetKillFeedColorOrDefault(options), messageBroker)
            },
            onSelect);
    }

    public static PlayerKillFeedColor GetKillFeedColorOrDefault(CoopOptionsData options)
    {
        var sectionOptions = (options ?? new CoopOptionsData()).GetSectionOrDefault(
            TabId,
            KillFeedSection.SectionId,
            new KillFeedSectionOptions());

        return sectionOptions.GetKillFeedColorOrDefault();
    }

    public static bool TryGetKillFeedColor(CoopOptionsData options, out PlayerKillFeedColor color)
    {
        color = default;

        if (options == null) return false;
        if (!options.TryGetSection<KillFeedSectionOptions>(TabId, KillFeedSection.SectionId, out var sectionOptions)) return false;

        return sectionOptions.TryGetKillFeedColor(out color);
    }
}
