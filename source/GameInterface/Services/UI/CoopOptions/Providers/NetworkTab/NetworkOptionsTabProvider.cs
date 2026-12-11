using Common.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.UI.CoopOptions.Providers.NetworkTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.NetworkTab;

/// <summary>Builds the local network options tab.</summary>
public class NetworkOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "NetworkTab";
    public static string TabName => new TextObject("{=str_coop_options_tab_network}Network").ToString();
    public static string SectionTitleText => new TextObject("{=str_coop_options_network_movement_bandwidth}Movement Bandwidth").ToString();
    public static string SectionDescriptionText => new TextObject(
        "{=str_coop_options_network_description}Limits compressed movement data uploaded and downloaded by this client. Changes apply when the next mission opens.").ToString();
    public static string UploadText => new TextObject("{=str_coop_options_network_upload_limit}Upload limit").ToString();
    public static string DownloadText => new TextObject("{=str_coop_options_network_download_limit}Download limit").ToString();
    public static string UnitText => new TextObject("{=str_coop_options_network_unit}MiB/s").ToString();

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
            TabName,
            new CoopOptionsSectionVM[]
            {
                new NetworkSection(upload, download),
            },
            onSelect);
    }
}
