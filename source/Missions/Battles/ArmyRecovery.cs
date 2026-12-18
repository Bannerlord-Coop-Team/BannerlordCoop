using Common.Logging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Battles;

internal enum ArmyRosterResult
{
    Valid,
    WaitingForGrant,
    DuplicateOrUnknownAgent,
    MissingSurvivor,
    DuplicateSeed,
    SupplyMismatch,
    UnlistedTroop,
    InactiveAgent,
}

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
    private readonly INetworkAgentRegistry registry;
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

    public ArmyRecovery(IBattleNetwork network, IBattleSession session, IArmyMembers members,
        INetworkAgentRegistry registry, IArmyReserves reserves,
        IHostEpochPolicy epochs, Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers, Action endMission)
    {
        this.network = network;
        this.session = session;
        this.members = members;
        this.registry = registry;
        this.reserves = reserves;
        this.epochs = epochs;
        this.suppliers = suppliers;
        this.endMission = endMission;
    }

    public PartyReserve[] GetGrants(BattleArmy army) =>
        suppliers(session.InstanceId).SelectMany(s => s.GetArmyGrants(army.MapEventPartyIds)).ToArray();

    public void RestoreSupply(NetworkRestoreArmySupply supply, bool initialSent)
    {
        reserves.Register(supply.Remaining);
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
        var request = new NetworkRequestInitialArmyLayout(session.InstanceId, session.HostEpoch, parties);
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
        var survivors = members.Survivors(Army);
        foreach (var id in survivors)
        {
            if (!recoveryRosters.TryGetValue(id, out var roster)) return false;
            if (roster.Survivors == null || !survivors.SequenceEqual(roster.Survivors)) return false;
        }
        return true;
    }

    // ArmyDeployment.Flush polls here. Retry on a new grant or replay until all survivors agree.
    public NetworkInitialArmyLayout TryPrepareInitial(Func<ArmyFormation[]> capture)
    {
        if (!recoveryChanged || initialRequest?.HostEpoch != session.HostEpoch || !NeedsReplay) return null;
        recoveryChanged = false;
        if (!AllSurvivorsAgree()) return null;

        var formations = capture();
        var (result, remaining) = PrepareInitial(Army.MapEventPartyIds, recoveryRosters.Values, initialRequest.HostGrants, formations);
        if (result == ArmyRosterResult.WaitingForGrant)
        {
            Logger.Information("Waiting for regranted parties for army {Leader}", Army.LeaderId);
            return null;
        }
        initialRequest = null;
        if (!CheckInitial(result)) return null;
        reserves.Replace(remaining);
        var layout = new NetworkArmyLayout(session.InstanceId, Army.LeaderId, 1, formations, reserves: reserves.Split(formations));
        return new NetworkInitialArmyLayout(session.InstanceId, session.OwnControllerId, session.HostEpoch, layout);
    }

    public bool AcceptInitialLayout(NetworkArmyLayout layout, IEnumerable<CoopAgentInfo> fielded) =>
        CheckInitial(ValidateInitial(layout, fielded, !members.IsDeparted(Army.LeaderId)));

    private bool CheckInitial(ArmyRosterResult result)
    {
        if (result == ArmyRosterResult.Valid) return true;
        Logger.Error("Invalid initial deployment for army {Leader}: {Failure}", Army.LeaderId, result);
        endMission();
        return false;
    }

    private (ArmyRosterResult Result, PartyReserve[] Remaining) PrepareInitial(
        string[] parties, IEnumerable<NetworkArmyRecoveryRoster> survivors, PartyReserve[] hostGrants,
        ArmyFormation[] formations)
    {
        var ids = formations.SelectMany(f => f.Agents ?? Array.Empty<Guid>());
        var fielded = new Dictionary<Guid, (string Party, int Seed)>();
        foreach (var id in ids)
        {
            if (fielded.ContainsKey(id) || !registry.TryGetAgentInfo(id, out var info))
                return (ArmyRosterResult.DuplicateOrUnknownAgent, null);
            if (info.Agent.Origin is not CoopAgentOrigin origin) return (ArmyRosterResult.DuplicateOrUnknownAgent, null);
            fielded.Add(id, (origin.MapEventPartyId, origin.UniqueSeed));
        }

        var expected = new HashSet<Guid>(survivors.SelectMany(r => r.Agents ?? Array.Empty<Guid>()));
        if (fielded.Keys.Any(id => !expected.Contains(id))) return (ArmyRosterResult.DuplicateOrUnknownAgent, null);
        if (expected.Count != fielded.Count) return (ArmyRosterResult.MissingSurvivor, null);

        return Reconcile(parties, MergeGrants(hostGrants, survivors), fielded.Values);
    }

    private static Dictionary<string, PartyReserve> MergeGrants(PartyReserve[] hostGrants,
        IEnumerable<NetworkArmyRecoveryRoster> survivors)
    {
        var grants = (hostGrants ?? Array.Empty<PartyReserve>()).ToDictionary(p => p.PartyId);
        foreach (var roster in survivors)
            foreach (var party in roster.Grants ?? Array.Empty<PartyReserve>())
                grants[party.PartyId] = party;

        return grants;
    }

    internal static (ArmyRosterResult Result, PartyReserve[] Remaining) Reconcile(
        string[] parties, Dictionary<string, PartyReserve> grants,
        IEnumerable<(string Party, int Seed)> liveSeeds)
    {
        var fielded = new HashSet<(string Party, int Seed)>();
        foreach (var seed in liveSeeds)
            if (!fielded.Add(seed)) return (ArmyRosterResult.DuplicateSeed, null);

        var remaining = new List<PartyReserve>();
        var eligible = new HashSet<(string Party, int Seed)>();
        foreach (var id in parties)
        {
            if (!grants.TryGetValue(id, out var grant)) return (ArmyRosterResult.WaitingForGrant, null);
            var entries = grant.Entries ?? Array.Empty<TroopReserveEntry>();
            var waiting = new List<TroopReserveEntry>();
            for (int i = 0; i < entries.Length; i++)
            {
                var key = (id, entries[i].Seed);
                if (!eligible.Add(key)) return (ArmyRosterResult.DuplicateSeed, null);
                bool live = fielded.Remove(key);
                // Surviving suppliers must match their fielded prefix. A departed supplier's
                // progress can differ from the mesh, so recover its missing seeds individually.
                bool supplied = i < grant.SuppliedCount;
                if (grant.IsReceiverPlayerParty && live != supplied) return (ArmyRosterResult.SupplyMismatch, null);
                if (!live) waiting.Add(entries[i]);
            }
            if (waiting.Count > 0) remaining.Add(new PartyReserve(id, 0, waiting.ToArray()));
        }
        if (fielded.Count != 0) return (ArmyRosterResult.UnlistedTroop, null);
        return (ArmyRosterResult.Valid, remaining.ToArray());
    }

    // A returning leader can field a soldier the survivors counted in reserves. Match it exactly once.
    private static ArmyRosterResult ValidateInitial(NetworkArmyLayout layout, IEnumerable<CoopAgentInfo> fielded, bool leaderPresent)
    {
        var rows = fielded.Select(info =>
        {
            var origin = (CoopAgentOrigin)info.Agent.Origin;
            return (info.AgentId, origin.MapEventPartyId, origin.UniqueSeed);
        });
        return ValidateCoverage(layout, rows, leaderPresent);
    }

    internal static ArmyRosterResult ValidateCoverage(NetworkArmyLayout layout, IEnumerable<(Guid AgentId, string Party, int Seed)> fielded,
        bool leaderPresent)
    {
        var expected = new HashSet<Guid>();
        foreach (var formation in layout.Formations ?? Array.Empty<ArmyFormation>())
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
                if (!expected.Add(id)) return ArmyRosterResult.DuplicateOrUnknownAgent;

        var unfielded = new HashSet<(string Party, int Seed)>();
        if (leaderPresent)
        {
            foreach (var party in layout.Reserves ?? Array.Empty<ArmyReserveSlots>())
            {
                foreach (var seed in party.Seeds ?? Array.Empty<int>())
                    if (!unfielded.Add((party.PartyId, seed))) return ArmyRosterResult.DuplicateSeed;
            }
        }

        foreach (var info in fielded)
        {
            if (expected.Remove(info.AgentId)) continue;
            if (!unfielded.Remove((info.Party, info.Seed))) return ArmyRosterResult.UnlistedTroop;
        }
        return expected.Count == 0 ? ArmyRosterResult.Valid : ArmyRosterResult.InactiveAgent;
    }

    public void Finish()
    {
        Complete = true;
        initialRequest = null;
        recoveryRosters.Clear();
    }
}
