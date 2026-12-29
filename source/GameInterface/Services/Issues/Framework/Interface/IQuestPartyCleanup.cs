using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Tracks temporary parties and heroes on the server until they can safely leave the campaign.</summary>
public interface IQuestPartyCleanup
{
    void Track(MobileParty party, Hero temporaryHero = null);
    void RemoveWhenFree(MobileParty party, Hero temporaryHero = null);
    void SyncData(IDataStore store);
    void RemoveLoadedParties();
}
