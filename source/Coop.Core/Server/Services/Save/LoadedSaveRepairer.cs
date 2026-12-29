using GameInterface.Services.Clans;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties;

namespace Coop.Core.Server.Services.Save;

/// <summary>
/// Runs the server's save repairs after object lifetimes are patched and before players can join.
/// </summary>
public interface ILoadedSaveRepairer
{
    void RepairLoadedSave();
}

/// <inheritdoc cref="ILoadedSaveRepairer"/>
internal sealed class LoadedSaveRepairer : ILoadedSaveRepairer
{
    private readonly IMapEventLoadCleaner mapEventLoadCleaner;
    private readonly IQuestPartyCleanup questPartyCleanup;
    private readonly ILeaderlessClanResolver leaderlessClanResolver;
    private readonly IEmptyLordPartyResetter emptyLordPartyResetter;
    private readonly IBattleRewardLoadRepairer battleRewardLoadRepairer;

    public LoadedSaveRepairer(
        IMapEventLoadCleaner mapEventLoadCleaner,
        IQuestPartyCleanup questPartyCleanup,
        ILeaderlessClanResolver leaderlessClanResolver,
        IEmptyLordPartyResetter emptyLordPartyResetter,
        IBattleRewardLoadRepairer battleRewardLoadRepairer)
    {
        this.mapEventLoadCleaner = mapEventLoadCleaner;
        this.questPartyCleanup = questPartyCleanup;
        this.leaderlessClanResolver = leaderlessClanResolver;
        this.emptyLordPartyResetter = emptyLordPartyResetter;
        this.battleRewardLoadRepairer = battleRewardLoadRepairer;
    }

    public void RepairLoadedSave()
    {
        mapEventLoadCleaner.CleanUpLoadedMapEvents();
        questPartyCleanup.RemoveLoadedParties();
        leaderlessClanResolver.RepairLoadedClans();
        emptyLordPartyResetter.ResetEmptyLordParties();
        battleRewardLoadRepairer.RepairLoadedRewards();
    }
}
