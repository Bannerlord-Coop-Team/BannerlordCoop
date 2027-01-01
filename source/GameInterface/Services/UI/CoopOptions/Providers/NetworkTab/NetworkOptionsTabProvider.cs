using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.UI.CoopOptions.Providers.NetworkTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.NetworkTab;

/// <summary>Builds the local network options tab.</summary>
public class NetworkOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "NetworkTab";
    public static TextObject TabName => new TextObject("{=str_coop_options_tab_network}Network");

    public string Id => TabId;

    public bool IsAvailable(ModOptions modOptions) => true;

    public CoopOptionsTabVM CreateTab(
        CoopOptionsData options,
        IMessageBroker messageBroker,
        Action<CoopOptionsTabVM> onSelect)
    {
        NetworkSectionOptions sectionOptions = null;
        options?.TryGetSection(TabId, NetworkSection.SectionId, out sectionOptions);

        double upload = LocalMovementBandwidth.DefaultMiBPerSecond;
        double download = LocalMovementBandwidth.DefaultMiBPerSecond;
        if (sectionOptions != null)
        {
            if (sectionOptions.TryGetUpload(out double savedUpload))
                upload = savedUpload;
            if (sectionOptions.TryGetDownload(out double savedDownload))
                download = savedDownload;
        }

        return new CoopOptionsTabVM(
            Id,
            TabName.ToString(),
            new CoopOptionsSectionVM[]
            {
                new NetworkSection(upload, download),
            },
            onSelect);
    }
}
