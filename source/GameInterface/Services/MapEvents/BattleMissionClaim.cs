using Common;
using Common.Network;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Reads a battle's claim, gives its mission claim back and takes it again, and tells the clients each time
/// it changed (BR-003, BR-017).</summary>
public interface IBattleMissionClaim
{
    /// <summary>Whether a mission or a simulation has the battle. A mission has it from the moment its first player loads.</summary>
    bool IsClaimed(string mapEventId);

    /// <summary>Gives the claim back, so both ways to resolve the battle open again.</summary>
    void Release(string mapEventId);

    /// <summary>Claims the battle again for a player who gets in after it was given back. False while a player simulation
    /// has it.</summary>
    bool TryRetake(string mapEventId);
}

/// <inheritdoc cref="IBattleMissionClaim"/>
internal class BattleMissionClaim : IBattleMissionClaim
{
    private readonly INetwork network;

    public BattleMissionClaim(INetwork network)
    {
        this.network = network;
    }

    public bool IsClaimed(string mapEventId) => ServerBattleModeArbiter.IsClaimed(mapEventId);

    public void Release(string mapEventId)
    {
        if (ServerBattleModeArbiter.ReleaseMission(mapEventId))
            Announce(mapEventId, BattleStartMode.Unclaimed);
    }

    public bool TryRetake(string mapEventId)
    {
        if (!ServerBattleModeArbiter.TryClaimMission(mapEventId, out var isNewClaim))
            return false;

        if (isNewClaim)
            Announce(mapEventId, BattleStartMode.Mission);
        return true;
    }

    // A failed send must not stop what the caller does after the claim changed.
    private void Announce(string mapEventId, BattleStartMode mode) =>
        GameThread.RunSafe(() => network.SendAll(new NetworkBattleModeSet(mapEventId, (int)mode)));
}
