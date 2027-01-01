using GameInterface.Services.Clans;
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
    private readonly ILeaderlessClanResolver leaderlessClanResolver;
    private readonly IEmptyLordPartyResetter emptyLordPartyResetter;
    private readonly IBattleRewardLoadRepairer battleRewardLoadRepairer;

    public LoadedSaveRepairer(
        IMapEventLoadCleaner mapEventLoadCleaner,
        ILeaderlessClanResolver leaderlessClanResolver,
        IEmptyLordPartyResetter emptyLordPartyResetter,
        IBattleRewardLoadRepairer battleRewardLoadRepairer)
    {
        this.mapEventLoadCleaner = mapEventLoadCleaner;
        this.leaderlessClanResolver = leaderlessClanResolver;
        this.emptyLordPartyResetter = emptyLordPartyResetter;
        this.battleRewardLoadRepairer = battleRewardLoadRepairer;
    }

    public void RepairLoadedSave()
    {
        mapEventLoadCleaner.CleanUpLoadedMapEvents();
        leaderlessClanResolver.RepairLoadedClans();
        emptyLordPartyResetter.ResetEmptyLordParties();
        battleRewardLoadRepairer.RepairLoadedRewards();
    }
}
