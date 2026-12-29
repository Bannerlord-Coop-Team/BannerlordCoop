using Common.Util;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.LogEntries;

namespace GameInterface.Services.BattleWreckages.Interfaces;

public interface IBattleWreckageInterface : IGameAbstraction
{
    /// <summary>[Client] The end of vanilla BattleWreckage.CreateWreckage, which never runs on a client.</summary>
    void AddWreckageToMap(BattleWreckage battleWreckage);
}

public class BattleWreckageInterface : IBattleWreckageInterface
{
    public void AddWreckageToMap(BattleWreckage battleWreckage)
    {
        using (new AllowedThread())
        {
            Campaign.Current.CampaignObjectManager.AddWreckage(battleWreckage);
            CampaignEventDispatcher.Instance.OnMapInteractableCreated(battleWreckage);
            LogEntry.AddLogEntry(new WreckageCreatedLogEntry(battleWreckage));
        }
    }
}
