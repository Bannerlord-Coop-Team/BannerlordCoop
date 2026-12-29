using Common;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Reads the temporary gangs even when a save is loaded with quest patches disabled.</summary>
public sealed class RivalGangCleanupBehavior : CampaignBehaviorBase
{
    public override void RegisterEvents() { }

    public override void SyncData(IDataStore dataStore)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles))
            battles.SyncData(dataStore);
    }
}
