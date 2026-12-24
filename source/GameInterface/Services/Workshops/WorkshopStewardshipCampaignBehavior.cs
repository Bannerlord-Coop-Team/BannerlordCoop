using Common;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Workshops;

public sealed class WorkshopStewardshipCampaignBehavior : CampaignBehaviorBase
{
    public override void RegisterEvents() { }

    public override void SyncData(IDataStore dataStore)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<WorkshopManagement>(out var management))
            management.SyncData(dataStore);
    }
}
