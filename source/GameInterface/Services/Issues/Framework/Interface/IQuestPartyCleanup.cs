using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Tracks temporary parties on the server until they can safely leave the campaign.</summary>
public interface IQuestPartyCleanup
{
    void Track(MobileParty party);
    void RemoveWhenFree(MobileParty party);
    void SyncData(IDataStore store);
    void RemoveLoadedParties();
}
