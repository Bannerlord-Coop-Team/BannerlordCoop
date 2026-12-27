using Common;
using Common.Network;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.Missions;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Reads a battle's claim, gives the battle to its live mission or takes it back, and tells the clients how
/// it is being resolved (BR-003, BR-017).</summary>
public interface IBattleMissionClaim
{
    /// <summary>Whether a mission or a simulation has the battle. A mission has it from the moment its first player loads.</summary>
    bool IsClaimed(string mapEventId);

    /// <summary>Claims the battle for its mission without telling the clients yet. False while a player simulation has
    /// it.</summary>
    bool TryClaimMission(string mapEventId, out bool isNewClaim);

    /// <summary>Tells the clients how the battle is being resolved. A failed send is logged and doesn't stop the
    /// caller.</summary>
    void Announce(string mapEventId, BattleStartMode mode);

    /// <summary>Gives the mission's claim back, so both ways to resolve the battle open again.</summary>
    void Release(string mapEventId);

    /// <summary>Makes sure that the mission has the battle for every player who gets in. A claim that is still held stays
    /// as it is and the clients hear nothing. False while a player simulation has the battle.</summary>
    bool TryClaimForEntrant(string mapEventId);

    /// <summary>Hands on a battle whose player simulation was just released: to its mission while a player is in there,
    /// otherwise it opens again. True when the mission has it now.</summary>
    bool ReturnAfterSimulation(string mapEventId);
}

/// <inheritdoc cref="IBattleMissionClaim"/>
internal class BattleMissionClaim : IBattleMissionClaim
{
    private readonly INetwork network;
    private readonly IMissionMembershipRegistry missionMembership;

    // Only the server registers IMissionMembershipRegistry, so it is null on a client.
    public BattleMissionClaim(INetwork network, IMissionMembershipRegistry missionMembership = null)
    {
        this.network = network;
        this.missionMembership = missionMembership;
    }

    public bool IsClaimed(string mapEventId) => ServerBattleModeArbiter.IsClaimed(mapEventId);

    public bool TryClaimMission(string mapEventId, out bool isNewClaim) =>
        ServerBattleModeArbiter.TryClaimMission(mapEventId, out isNewClaim);

    public void Announce(string mapEventId, BattleStartMode mode) =>
        GameThread.RunSafe(() => network.SendAll(new NetworkBattleModeSet(mapEventId, (int)mode)),
            context: $"Announce {mode} for battle {mapEventId}");

    public void Release(string mapEventId)
    {
        if (ServerBattleModeArbiter.ReleaseMission(mapEventId))
            Announce(mapEventId, BattleStartMode.Unclaimed);
    }

    public bool TryClaimForEntrant(string mapEventId)
    {
        if (!TryClaimMission(mapEventId, out var isNewClaim))
            return false;

        if (isNewClaim)
            Announce(mapEventId, BattleStartMode.Mission);
        return true;
    }

    public bool ReturnAfterSimulation(string mapEventId)
    {
        if (missionMembership?.IsInstanceOccupied(mapEventId) == true && TryClaimForEntrant(mapEventId))
            return true;

        Announce(mapEventId, BattleStartMode.Unclaimed);
        return false;
    }
}
