using Common;
using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>Restores temporary parties before the server purges disabled quests and repairs loaded battles.</summary>
public sealed class QuestPartyCleanupBehavior : CampaignBehaviorBase
{
    public override void RegisterEvents() { }

    public override void SyncData(IDataStore dataStore)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IQuestPartyCleanup>(out var cleanup))
            cleanup.SyncData(dataStore);
    }
}
