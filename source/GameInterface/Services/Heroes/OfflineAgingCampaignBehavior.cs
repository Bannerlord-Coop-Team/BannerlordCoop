using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Heroes;

/// <summary>
/// Drives <see cref="IOfflineAging"/> from the campaign's hourly tick, and settles it before each save.
/// </summary>
public sealed class OfflineAgingCampaignBehavior : CampaignBehaviorBase
{
    private readonly IOfflineAging offlineAging;

    public OfflineAgingCampaignBehavior(IOfflineAging offlineAging)
    {
        this.offlineAging = offlineAging;
    }

    public override void RegisterEvents()
    {
        CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, offlineAging.OnHourlyTick);
        CampaignEvents.OnBeforeSaveEvent.AddNonSerializedListener(this, offlineAging.SettleOwedHours);
    }

    public override void SyncData(IDataStore dataStore)
    {
    }
}
