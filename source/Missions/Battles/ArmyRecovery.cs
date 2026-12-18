using Common.Logging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Battles;

/// <summary>Reconciles the party grants and private previews after loss of the leader.</summary>
public interface IArmyRecovery
{
    bool Complete { get; }
    bool NeedsReplay { get; }
    bool OwnReplaySent { get; }
    void Invalidate(string controller);
    void RecordRecovery(NetworkArmyRecoveryRoster roster);
    void RequestInitial(NetworkRequestInitialArmyLayout request);
    void RequestFromSurvivor(BattleArmy army, PartyReserve[] grants);
    void SendRemainingSupply(BattleArmy army, string controller, IEnumerable<CoopAgentInfo> fielded);
    void RestoreSupply(NetworkRestoreArmySupply supply, bool initialSent);
    PartyReserve[] GetGrants(BattleArmy army);
    NetworkInitialArmyLayout TryPrepareInitial(Func<ArmyFormation[]> capture);
    bool AcceptInitialLayout(NetworkArmyLayout layout, IEnumerable<CoopAgentInfo> fielded);
    void Finish();
}

/// <summary>Only the selected survivor may propose a split, after every surviving supplier agrees.</summary>
public sealed class ArmyRecovery : IArmyRecovery
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyRecovery>();
    private readonly IBattleNetwork network;
    private readonly IBattleSession session;
    private readonly IArmyMembers members;
    private readonly IArmyReserves reserves;
    private readonly IHostEpochPolicy epochs;
    private readonly Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers;
    private readonly Action endMission;
    private readonly Dictionary<string, NetworkArmyRecoveryRoster> recoveryRosters = new();
    private bool recoveryChanged;
    private NetworkRequestInitialArmyLayout initialRequest;

    private BattleArmy Army => members.Army;
    public bool Complete { get; private set; }
    public bool NeedsReplay => Army != null && members.IsDeparted(Army.LeaderId) && !Complete;
    public bool OwnReplaySent => recoveryRosters.ContainsKey(session.OwnControllerId);

    public ArmyRecovery(IBattleNetwork network, IBattleSession session, IArmyMembers members, IArmyReserves reserves,
        IHostEpochPolicy epochs, Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers, Action endMission)
    {
        this.network = network;
        this.session = session;
        this.members = members;
        this.reserves = reserves;
        this.epochs = epochs;
        this.suppliers = suppliers;
        this.endMission = endMission;
    }

    public PartyReserve[] GetGrants(BattleArmy army) =>
        suppliers(session.InstanceId).SelectMany(s => s.GetArmyGrants(army.MapEventPartyIds)).ToArray();

    public void RestoreSupply(NetworkRestoreArmySupply supply, bool initialSent)
    {
        reserves.Register(supply.HostGrants);
        if (initialSent) reserves.Register(GetGrants(Army).Select(p => p.Remaining()).ToArray());
        else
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
            remaining.Add(missing.Contains(party.PartyId)
                ? new PartyReserve(party.PartyId, 0, party.Entries)
                : party.Remaining());
        }
        if (remaining.Count != 0 || missing.Count != 0)
            network.Send(controller, new NetworkRestoreArmySupply(session.InstanceId, session.HostEpoch,
                remaining.ToArray(), missing.ToArray()));
    }

    public void RequestFromSurvivor(BattleArmy army, PartyReserve[] grants)
    {
        var survivor = members.FirstSurvivor(army);
        if (survivor == null) return;
        PartyReserve[] parties;
        if (grants == null) parties = GetGrants(army);
        else parties = grants.Where(p => army.MapEventPartyIds.Contains(p.PartyId)).ToArray();
        // The leader's party belongs to the host on disconnect, even if its roster is empty.
        if (parties.Length == 0) return;
        var request = new NetworkRequestInitialArmyLayout(session.InstanceId, session.OwnControllerId, session.HostEpoch, parties);
        if (session.IsOwn(survivor)) RequestInitial(request);
        else network.Send(survivor, request);
    }

    // A different set of survivors or a newly adopted batch requires a fresh local replay.
    public void Invalidate(string controller)
    {
        if (controller == Army.LeaderId && !members.IsDeparted(controller)) initialRequest = null;
        recoveryRosters.Remove(controller);
        recoveryRosters.Remove(session.OwnControllerId);
    }

    public void RecordRecovery(NetworkArmyRecoveryRoster roster)
    {
        recoveryRosters[roster.ControllerId] = roster;
        recoveryChanged = true;
    }

    public void RequestInitial(NetworkRequestInitialArmyLayout request)
    {
        if (Complete || request.InstanceId != session.InstanceId) return;
        if (epochs.IsStale(request.HostEpoch, session.HostEpoch)) return;
        initialRequest = request;
        recoveryChanged = true;
    }

    private bool AllSurvivorsAgree()
    {
        var survivors = Army.Controllers.Where(id => !members.IsDeparted(id)).ToArray();
        foreach (var id in survivors)
        {
            if (!recoveryRosters.TryGetValue(id, out var roster)) return false;
            if (roster.Survivors == null || !survivors.SequenceEqual(roster.Survivors)) return false;
        }
        return true;
    }

    public NetworkInitialArmyLayout TryPrepareInitial(Func<ArmyFormation[]> capture)
    {
        if (!recoveryChanged || initialRequest?.HostEpoch != session.HostEpoch || !NeedsReplay) return null;
        recoveryChanged = false;
        if (!AllSurvivorsAgree()) return null;

        var formations = capture();
        var result = reserves.PrepareInitial(Army.MapEventPartyIds, recoveryRosters.Values, initialRequest.HostGrants, formations);
        if (result == ArmyRosterResult.WaitingForGrant)
        {
            Logger.Information("Waiting for regranted parties for army {Leader}", Army.LeaderId);
            return null;
        }
        initialRequest = null;
        if (!CheckInitial(result)) return null;
        var layout = new NetworkArmyLayout(session.InstanceId, Army.LeaderId, 1, formations, reserves: reserves.Split(formations));
        return new NetworkInitialArmyLayout(session.InstanceId, session.OwnControllerId, session.HostEpoch, layout);
    }

    public bool AcceptInitialLayout(NetworkArmyLayout layout, IEnumerable<CoopAgentInfo> fielded) =>
        CheckInitial(reserves.ValidateInitial(layout, fielded, !members.IsDeparted(Army.LeaderId)));

    private bool CheckInitial(ArmyRosterResult result)
    {
        if (result == ArmyRosterResult.Valid) return true;
        Logger.Error("Invalid initial deployment for army {Leader}: {Failure}", Army.LeaderId, result);
        endMission();
        return false;
    }

    public void Finish()
    {
        Complete = true;
        initialRequest = null;
        recoveryRosters.Clear();
    }
}
