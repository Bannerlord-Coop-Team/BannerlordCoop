using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Battles;

/// <summary>Reads authoritative grants for previews and restores supply when an army member returns.</summary>
public interface IArmySupply
{
    void SendRemainingSupply(BattleArmy army, string controller, IEnumerable<CoopAgentInfo> fielded);
    void RestoreSupply(BattleArmy army, NetworkRestoreArmySupply supply, bool initialSent);
    PartyReserve[] GetGrants(BattleArmy army);
}

public sealed class ArmySupply : IArmySupply
{
    private readonly IBattleNetwork network;
    private readonly IBattleSession session;
    private readonly IArmyReserves reserves;
    private readonly Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers;

    public ArmySupply(IBattleNetwork network, IBattleSession session, IArmyReserves reserves,
        Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers)
    {
        this.network = network;
        this.session = session;
        this.reserves = reserves;
        this.suppliers = suppliers;
    }

    public PartyReserve[] GetGrants(BattleArmy army) =>
        suppliers(session.InstanceId).SelectMany(s => s.GetArmyGrants(army.MapEventPartyIds)).ToArray();

    public void RestoreSupply(BattleArmy army, NetworkRestoreArmySupply supply, bool initialSent)
    {
        reserves.Register(supply.Remaining);
        if (initialSent)
        {
            // We already fielded a wave. Local counts supersede the host's earlier snapshot.
            reserves.Register(GetGrants(army).Select(p => p.Remaining()).ToArray());
            return;
        }

        // Before fielding, rewind only parties whose private previews disappeared.
        foreach (var supplier in suppliers(session.InstanceId))
            supplier.RestoreLostPreviews(supply.LostPreviews ?? Array.Empty<string>());
    }

    // The outside host saw no private previews. Keep its actual fielded parties on the retained
    // handoff path, but let the first returning supplier field parties whose only copies disappeared.
    public void SendRemainingSupply(BattleArmy army, string controller, IEnumerable<CoopAgentInfo> fielded)
    {
        var missing = new HashSet<string>(army.MapEventPartyIds);
        foreach (var info in fielded)
            missing.Remove(((CoopAgentOrigin)info.Agent.Origin).MapEventPartyId);

        var remaining = new List<PartyReserve>();
        foreach (var party in GetGrants(army))
        {
            if (missing.Contains(party.PartyId)) remaining.Add(new PartyReserve(party.PartyId, 0, party.Entries));
            else remaining.Add(party.Remaining());
        }
        if (remaining.Count != 0 || missing.Count != 0)
            network.Send(controller, new NetworkRestoreArmySupply(session.InstanceId, session.HostEpoch,
                remaining.ToArray(), missing.ToArray()));
    }
}
