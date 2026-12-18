using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.MapTimeTab.Sections;

/// <summary>
/// Provides the Coop Options binding for the mission map time display
/// </summary>
public class MapTimeSection : CoopOptionsSectionVM
{
    internal static TextObject Title => new TextObject("{=str_coop_options_tab_map_time}Map Time");

    public const string SectionId = "MapTimeSection";
    private bool showMapTimeInMissions;

    public MapTimeSection(bool showMapTimeInMissions)
    {
        this.showMapTimeInMissions = showMapTimeInMissions;
    }
    
    public override string Id => SectionId;
    public string TitleText => Title.ToString();
    public string DescriptionText => new TextObject("{=str_coop_options_map_time_description}Configure the map time display shown while inside missions.").ToString();
    public string ShowMapTimeInMissionsText => new TextObject("{=str_coop_options_show_map_time}Show Map Time in Missions").ToString();

    [DataSourceProperty]
    public bool ShowMapTimeInMissions
    {
        get => showMapTimeInMissions;
        set
        {
            if (showMapTimeInMissions == value) return;
            showMapTimeInMissions = value;
            OnPropertyChanged(nameof(ShowMapTimeInMissions));
        }
    }

    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(
            tabId,
            Id,
            new MapTimeSectionOptions
            {
                ShowMapTimeInMissions = showMapTimeInMissions
            });
    }
}