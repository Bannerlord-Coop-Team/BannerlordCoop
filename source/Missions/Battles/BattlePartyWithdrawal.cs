using Common.Logging;
using Serilog;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Takes a departed player's own party out of the battle on this client, as a withdrawal, not a casualty. At sea the ship
/// replicator calls it once the player's hulls are gone, so the hull removal withdraws their crew first.
/// </summary>
public interface IBattlePartyWithdrawal
{
    /// <summary>
    /// [Game thread] Fades out the departed controller's own-party troops still in the battle, whoever holds them now;
    /// <paramref name="wasHost"/> is whether it hosted the battle when it left.
    /// </summary>
    void WithdrawParty(string controllerId, bool wasHost);
}

/// <inheritdoc cref="IBattlePartyWithdrawal"/>
public class BattlePartyWithdrawal : IBattlePartyWithdrawal
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattlePartyWithdrawal>();

    private readonly ICoopMissionComponent missionComponent;
    private readonly IBattleSession session;
    private readonly IBattleTroopWithdrawal troopWithdrawal;
    private readonly IBattleAgentFader fader;
    private readonly IBattlePlayerPartyResolver playerParties;
    private readonly Action<IReadOnlyCollection<Guid>> authorityChanged;

    public BattlePartyWithdrawal(
        ICoopMissionComponent missionComponent,
        IBattleSession session,
        IBattleTroopWithdrawal troopWithdrawal,
        IBattleAgentFader fader,
        IBattlePlayerPartyResolver playerParties,
        Action<IReadOnlyCollection<Guid>> authorityChanged)
    {
        this.missionComponent = missionComponent;
        this.session = session;
        this.troopWithdrawal = troopWithdrawal;
        this.fader = fader;
        this.playerParties = playerParties;
        this.authorityChanged = authorityChanged;
    }

    // Selects by ownership (not side, BR-051, nor holder: at sea a host change may have re-keyed leftovers before this runs).
    // An unresolved party keeps a host's troops for the adoption and falls back to a non-host's originally assigned agents.
    public void WithdrawParty(string controllerId, bool wasHost)
    {
        if (string.IsNullOrEmpty(controllerId) || session.IsOwn(controllerId)) return;

        var registry = missionComponent.AgentRegistry;
        var controllers = registry.GetControllerIds();
        var troops = controllers.SelectMany(registry.GetAgents).ToArray();

        if (troops.Length == 0) return;
        if (Mission.Current == null) return;

        if (!playerParties.TryGetPlayerParty(controllerId, out var retreaterParty, out var retreaterHero))
        {
            if (wasHost)
            {
                Logger.Warning("[BattleSync] Cannot resolve the withdrawn party of host {Controller}; its troops will be adopted instead of despawned", controllerId);
                return;
            }

            Logger.Warning("[BattleSync] Cannot resolve the withdrawn party of {Controller}; despawning the agents originally assigned to it instead", controllerId);
        }

        int candidates = 0;
        var despawnedRiders = new HashSet<Agent>();
        foreach (var info in troops)
        {
            if (info.IsMount) continue;
            candidates++;

            bool isRetreatersOwn = retreaterParty != null
                ? playerParties.IsOwnPartyAgent(info.RegisteredAgent, retreaterParty, retreaterHero)
                : info.OriginalOwner == controllerId;
            if (!isRetreatersOwn || !troopWithdrawal.Deregister(info.RegisteredAgent)) continue;

            var agent = info.Agent;
            if (agent == null) continue; // already deleted here, so there is no body to fade

            fader.FadeOut(agent, hideInstantly: false, hideMount: true);
            despawnedRiders.Add(agent);
        }

        // Include withdrawn riders' mounts under every holder. Keep surviving cavalry together for adoption.
        foreach (var holderId in controllers)
            CleanUpDepartedMounts(holderId, despawnedRiders, allMounts: !wasHost && holderId == controllerId);

        LogWithdrawal(controllerId, wasHost, despawnedRiders.Count, candidates);
    }

    // Reports the withdrawal. A non-host can leave troops without any of its own party. On land that is routine, because
    // the migrator hands them to the host. At sea nobody takes them over.
    private void LogWithdrawal(string controllerId, bool wasHost, int despawned, int candidates)
    {
        int stillKeyed = missionComponent.AgentRegistry.GetAgents(controllerId).Count(info => info.Agent != null && !info.IsMount);
        if (despawned > 0)
            Logger.Information("[BattleSync] Despawned {Count} withdrawn own-party troop(s) of {Role} {Controller}",
                despawned, wasHost ? "host" : "player", controllerId);
        else if (!wasHost && candidates > 0 && stillKeyed > 0)
        {
            var level = session.IsNaval ? LogEventLevel.Warning : LogEventLevel.Information;
            Logger.Write(level, "[BattleSync] Withdrawal of {Controller} matched 0 of its {Count} registered troop(s)", controllerId, stillKeyed);
        }
    }

    // [Game thread] Remove withdrawn riders' horses and any loose horses still keyed to the departing non-host.
    // A horse left under an absent controller has nobody to apply its damage.
    private void CleanUpDepartedMounts(string controllerId, HashSet<Agent> despawnedRiders, bool allMounts)
    {
        var registry = missionComponent.AgentRegistry;

        int removed = 0;
        int transferred = 0;
        var changedIds = new List<Guid>();
        foreach (var info in registry.GetAgents(controllerId))
        {
            if (!info.IsMount) continue;

            var agent = info.Agent;
            if (agent == null)
            {
                // A deleted horse has no rider to ask, so it only goes with all the others.
                if (!allMounts) continue;
                registry.RemoveAgent(info.AgentId);
                removed++;
                continue;
            }

            var rider = agent.RiderAgent;
            bool riderWithdrew = rider != null && despawnedRiders.Contains(rider);
            if (!allMounts && !riderWithdrew) continue;

            bool ridden = rider != null && rider.IsActive() && !riderWithdrew;
            if (ridden && registry.TryGetAgentInfo(rider, out var riderInfo))
            {
                // An army captain can leave while still holding another party's rider and horse.
                // On land the migrator hands both to the host together after this sweep.
                if (riderInfo.CurrentAuthority == controllerId) continue;
                if (registry.TryTransferAuthority(riderInfo.CurrentAuthority, info.AgentId))
                {
                    transferred++;
                    changedIds.Add(info.AgentId);
                    continue;
                }
            }

            if (!ridden)
                fader.FadeOut(agent, hideInstantly: false, hideMount: true);

            registry.RemoveAgent(info.AgentId);
            removed++;
        }

        if (changedIds.Count > 0) authorityChanged?.Invoke(changedIds);
        if (removed > 0 || transferred > 0)
            Logger.Information("[BattleSync] Cleaned up registered mount(s) of departed {Controller}: {Removed} removed, {Transferred} transferred to their riders' owners",
                controllerId, removed, transferred);
    }
}
