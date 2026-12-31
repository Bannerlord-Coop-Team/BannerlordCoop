using Common.Logging;
using Common.Network;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using Serilog;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Changes a mission's claim on a battle and tells the clients. <see cref="ServerBattleModeArbiter"/>
/// has the rule for when a claim ends.</summary>
public interface IBattleMissionClaim
{
    /// <summary>Opens both ways to resolve the battle again (BR-003, BR-017). A simulation keeps its claim.</summary>
    void Release(string mapEventId);

    /// <summary>
    /// Called for every player who gets into the battle's mission. Normally the mission has the claim already. After their
    /// join ran out it was given back, so it is claimed again unless a simulation has it (BR-003).
    /// </summary>
    void ClaimForEntrant(string mapEventId, string controllerId);
}

/// <inheritdoc cref="IBattleMissionClaim"/>
internal sealed class BattleMissionClaim : IBattleMissionClaim
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleMissionClaim>();

    private readonly INetwork network;

    public BattleMissionClaim(INetwork network)
    {
        this.network = network;
    }

    public void Release(string mapEventId)
    {
        if (ServerBattleModeArbiter.ReleaseMission(mapEventId))
            network.SendAll(new NetworkBattleModeSet(mapEventId, (int)BattleStartMode.Unclaimed));
    }

    public void ClaimForEntrant(string mapEventId, string controllerId)
    {
        if (!ServerBattleModeArbiter.TryClaimMission(mapEventId, out var isNewClaim))
        {
            Logger.Warning("{Controller} got into the mission of battle {MapEventId} while a simulation has it",
                controllerId, mapEventId);
        }
        else if (isNewClaim)
        {
            network.SendAll(new NetworkBattleModeSet(mapEventId, (int)BattleStartMode.Mission));
        }
    }
}
