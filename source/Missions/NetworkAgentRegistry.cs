using Common.Logging;
using GameInterface.Services.Entity;
using Missions.Agents.Packets;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace Missions;

/// <summary>
/// Associates mission <see cref="Agent"/>s with their networked id and the party they belong to.
/// </summary>
public interface INetworkAgentRegistry : IDisposable
{
    // Raised after the registry lock is released, on the thread that made the change.
    event Action<CoopAgentInfo> AgentBecameLocallyControlled;
    event Action<CoopAgentInfo> AgentRemoved;
    /// <summary>Raised when an id's cosmetic agent ends: deletion, or a new registration takes the id or the agent.</summary>
    event Action<Guid> CosmeticAgentForgotten;
    event Action AgentsCleared;

    /// <summary>Clears all data.</summary>
    void Clear();
    bool TryRegisterAgent(string controllerId, Guid agentId, Agent agent);
    bool TryRegisterAgent(
        string controllerId,
        Guid agentId,
        ushort movementId,
        Agent agent,
        long authorityRevision = 0);
    bool TryRegisterAgent(string controllerId, string originalOwner, Guid agentId, ushort movementId, Agent agent);
    bool TryRegisterAgent(
        string controllerId,
        string originalOwner,
        string movementScopeId,
        Guid agentId,
        ushort movementId,
        Agent agent,
        long authorityRevision = 0);
    bool RemoveController(string controllerId);
    bool RemoveAgent(Guid agentId);
    bool RemoveAgent(Agent agent);
    /// <summary>Distinguishes a removed identity from a spawn still in flight, even after native deletion.</summary>
    bool WasRemoved(Guid agentId);
    bool TryGetAgentInfo(Agent agent, out CoopAgentInfo agentInfo);
    bool TryGetAgentInfo(Guid agentId, out CoopAgentInfo agentInfo);
    // Cosmetic identities survive deregistration, but never native deletion or a mission reset.
    // Routed damage relies on this to resolve dead attackers and victims.
    bool TryGetCosmeticAgent(Guid agentId, out Agent agent);
    bool TryGetCosmeticAgentId(Agent agent, out Guid agentId);
    // Also gives the authority it last had and whether it is still registered, which a native drop after
    // deregistration needs.
    bool TryGetCosmeticAgentInfo(
        Agent agent, out CoopAgentInfo agentInfo, out bool locallyControlled, out bool registered);
    void ForgetCosmeticAgent(Agent agent);
    bool TryGetAgentInfo(string movementScopeId, ushort movementId, out CoopAgentInfo agentInfo);
    bool TryGetHeroAgentInfo(Hero hero, out CoopAgentInfo agentInfo);
    bool IsLocallyControlled(Guid agentId);
    bool IsLocallyControlled(Agent agent);
    bool TryTransferAuthority(string controllerId, Guid agentId);
    bool TryTransferAuthority(string controllerId, Guid agentId, long authorityRevision);
    bool TryTransferRiderAuthority(string controllerId, Guid agentId, long revision, Guid mountId, long mountRevision);
    bool TryReturnRetainedPlayer(string previousControllerId, string returningControllerId,
        Guid agentId, long previousRevision, Guid mountAgentId, long previousMountRevision);

    IReadOnlyCollection<CoopAgentInfo> GetAgents(string controllerId);

    /// <summary>
    /// Replaces the contents of <paramref name="destination"/> with the snapshot <see cref="GetAgents(string)"/>
    /// returns, so a per-tick caller can reuse one list instead of allocating an array each call.
    /// </summary>
    void GetAgents(string controllerId, List<CoopAgentInfo> destination);

    /// <summary>
    /// Every controller id that currently holds at least one registered agent (by CURRENT authority, the
    /// same keying as <see cref="GetAgents"/>). Snapshot — safe to iterate while the registry mutates.
    /// </summary>
    IReadOnlyCollection<string> GetControllerIds();
}

/// <inheritdoc cref="INetworkAgentRegistry"/>
public class NetworkAgentRegistry : INetworkAgentRegistry
{
    private static readonly ILogger Logger = LogManager.GetLogger<NetworkAgentRegistry>();

    // Register / remove / clear are cold (spawn, death) so a single lock around every access keeps the
    // two views consistent with each other.
    private readonly object gate = new();
    private readonly Dictionary<Agent, CoopAgentInfo> AgentToInfo = new();
    private readonly Dictionary<Guid, CoopAgentInfo> IdToInfo = new();
    private readonly HashSet<Guid> removedAgentIds = new();
    private readonly Dictionary<Agent, CoopAgentInfo> cosmeticAgentInfo = new();
    private readonly Dictionary<Guid, Agent> cosmeticAgents = new();
    private readonly Dictionary<(string Scope, ushort MovementId), CoopAgentInfo> MovementIdToInfo = new();
    private readonly Dictionary<string, List<CoopAgentInfo>> ControllerAgentMap = new();
    private readonly IControllerIdProvider controllerIdProvider;

    public event Action<CoopAgentInfo> AgentBecameLocallyControlled;
    public event Action<CoopAgentInfo> AgentRemoved;
    public event Action<Guid> CosmeticAgentForgotten;
    public event Action AgentsCleared;

    public NetworkAgentRegistry(IControllerIdProvider controllerIdProvider)
    {
        this.controllerIdProvider = controllerIdProvider;
    }

    public void Dispose() => Clear();

    /// <inheritdoc/>
    public void Clear()
    {
        lock (gate)
        {
            AgentToInfo.Clear();
            IdToInfo.Clear();
            removedAgentIds.Clear();
            cosmeticAgentInfo.Clear();
            cosmeticAgents.Clear();
            MovementIdToInfo.Clear();
            ControllerAgentMap.Clear();
        }
        AgentsCleared?.Invoke();
    }

    /// <inheritdoc/>
    public bool TryRegisterAgent(string controllerId, Guid agentId, Agent agent)
    {
        return TryRegisterAgent(
            controllerId, controllerId, controllerId, agentId, 0, agent, 0);
    }

    /// <inheritdoc/>
    public bool TryRegisterAgent(
        string controllerId,
        Guid agentId,
        ushort movementId,
        Agent agent,
        long authorityRevision = 0)
    {
        return TryRegisterAgent(
            controllerId,
            controllerId,
            controllerId,
            agentId,
            movementId,
            agent,
            authorityRevision);
    }

    /// <inheritdoc/>
    public bool TryRegisterAgent(
        string controllerId,
        string originalOwner,
        Guid agentId,
        ushort movementId,
        Agent agent)
    {
        return TryRegisterAgent(
            controllerId,
            originalOwner,
            originalOwner,
            agentId,
            movementId,
            agent,
            0);
    }

    /// <inheritdoc/>
    public bool TryRegisterAgent(
        string controllerId,
        string originalOwner,
        string movementScopeId,
        Guid agentId,
        ushort movementId,
        Agent agent,
        long authorityRevision = 0)
    {
        if (string.IsNullOrEmpty(controllerId))
        {
            Logger.Error($"{nameof(controllerId)} is null or empty.");
            return false;
        }

        if (string.IsNullOrEmpty(originalOwner))
        {
            Logger.Error($"{nameof(originalOwner)} is null or empty.");
            return false;
        }

        if (string.IsNullOrEmpty(movementScopeId))
        {
            Logger.Error($"{nameof(movementScopeId)} is null or empty.");
            return false;
        }

        if (agentId == Guid.Empty)
        {
            Logger.Error($"{nameof(agentId)} is empty.");
            return false;
        }

        if (agent == null)
        {
            Logger.Error($"{nameof(agent)} is null.");
            return false;
        }

        if (authorityRevision < 0)
        {
            Logger.Error($"{nameof(authorityRevision)} is negative.");
            return false;
        }

        var agentInfo = new CoopAgentInfo(
            controllerId,
            originalOwner,
            movementScopeId,
            agent,
            agentId,
            movementId,
            authorityRevision);

        Agent previousAgent;
        CoopAgentInfo previousInfo;
        lock (gate)
        {
            bool nativeAgentCollision = AgentToInfo.TryGetValue(agent, out var existingByAgent);
            bool canonicalIdCollision = IdToInfo.TryGetValue(agentId, out var existingById);
            CoopAgentInfo existingByMovement = null;
            bool movementIdCollision = movementId != 0 &&
                MovementIdToInfo.TryGetValue((movementScopeId, movementId), out existingByMovement);
            if (nativeAgentCollision || canonicalIdCollision || movementIdCollision)
            {
                CoopAgentInfo existing = existingByAgent ?? existingById ?? existingByMovement;
                Logger.Error(
                    "[AgentRegistry] Rejected agent registration: controller={ControllerId} " +
                    "originalOwner={OriginalOwner} agentId={AgentId} movementIdentity={Scope}/{MovementId} " +
                    "agentIndex={AgentIndex} nativeAgentCollision={NativeAgentCollision} " +
                    "canonicalIdCollision={CanonicalIdCollision} movementIdCollision={MovementIdCollision} " +
                    "existingAgentId={ExistingAgentId} existingAuthority={ExistingAuthority} " +
                    "existingMovementIdentity={ExistingScope}/{ExistingMovementId} existingAgentIndex={ExistingAgentIndex}",
                    controllerId,
                    originalOwner,
                    agentId,
                    movementScopeId,
                    movementId,
                    agent.Index,
                    nativeAgentCollision,
                    canonicalIdCollision,
                    movementIdCollision,
                    existing?.AgentId ?? Guid.Empty,
                    existing?.CurrentAuthority,
                    existing?.MovementScopeId,
                    existing?.MovementId ?? 0,
                    existing?.Agent?.Index ?? -1);
                return false;
            }

            AgentToInfo[agent] = agentInfo;
            IdToInfo[agentId] = agentInfo;
            removedAgentIds.Remove(agentId);
            if (cosmeticAgents.TryGetValue(agentId, out previousAgent))
                cosmeticAgentInfo.Remove(previousAgent);
            if (cosmeticAgentInfo.TryGetValue(agent, out previousInfo))
                cosmeticAgents.Remove(previousInfo.AgentId);
            cosmeticAgentInfo[agent] = agentInfo;
            cosmeticAgents[agentId] = agent;
            if (movementId != 0)
                MovementIdToInfo[(movementScopeId, movementId)] = agentInfo;

            if (!ControllerAgentMap.TryGetValue(agentInfo.CurrentAuthority, out var controlledAgents))
            {
                controlledAgents = new();
                ControllerAgentMap[agentInfo.CurrentAuthority] = controlledAgents;
            }

            controlledAgents.Add(agentInfo);
        }

        if (previousAgent != null) CosmeticAgentForgotten?.Invoke(agentId);
        if (previousInfo != null) CosmeticAgentForgotten?.Invoke(previousInfo.AgentId);
        if (controllerId == controllerIdProvider.ControllerId)
            AgentBecameLocallyControlled?.Invoke(agentInfo);
        return true;
    }

    public bool RemoveAgent(Agent agent)
    {
        CoopAgentInfo stored;
        lock (gate)
        {
            if (!AgentToInfo.TryGetValue(agent, out stored) || !RemoveAgentInternal(stored))
                return false;
        }
        AgentRemoved?.Invoke(stored);
        return true;
    }

    /// <inheritdoc/>
    public bool RemoveAgent(Guid agentId)
    {
        CoopAgentInfo stored;
        lock (gate)
        {
            if (!IdToInfo.TryGetValue(agentId, out stored) || !RemoveAgentInternal(stored))
                return false;
        }
        AgentRemoved?.Invoke(stored);
        return true;
    }

    private bool RemoveAgentInternal(CoopAgentInfo agentInfo)
    {
        if (!ControllerAgentMap.TryGetValue(agentInfo.CurrentAuthority, out var controlledAgents))
        {
            Logger.Warning("Failed to remove agent. ControllerId {ControllerId}, AgentId {AgentId}",
                agentInfo.CurrentAuthority, agentInfo.AgentId);
            return false;
        }

        bool succeeded = controlledAgents.Remove(agentInfo);
        // Drop the controller key with its last agent, the same pruning TryTransferAuthority does, because
        // GetControllerIds promises only controllers that still hold an agent.
        if (controlledAgents.Count == 0)
            ControllerAgentMap.Remove(agentInfo.CurrentAuthority);
        succeeded &= RemoveRegistration(agentInfo);
        return succeeded;
    }

    private bool RemoveRegistration(CoopAgentInfo agentInfo)
    {
        bool succeeded = IdToInfo.Remove(agentInfo.AgentId);
        removedAgentIds.Add(agentInfo.AgentId);
        succeeded &= AgentToInfo.Remove(agentInfo.RegisteredAgent);
        if (agentInfo.MovementId != 0)
            succeeded &= MovementIdToInfo.Remove((agentInfo.MovementScopeId, agentInfo.MovementId));
        return succeeded;
    }

    /// <inheritdoc/>
    public bool TryGetAgentInfo(Agent agent, out CoopAgentInfo agentInfo)
    {
        agentInfo = default;
        if (agent == null) return false;

        lock (gate)
        {
            return AgentToInfo.TryGetValue(agent, out agentInfo);
        }
    }

    /// <inheritdoc/>
    public bool TryGetAgentInfo(Guid agentId, out CoopAgentInfo agentInfo)
    {
        lock (gate)
        {
            return IdToInfo.TryGetValue(agentId, out agentInfo);
        }
    }

    public bool WasRemoved(Guid agentId)
    {
        lock (gate)
            return removedAgentIds.Contains(agentId);
    }

    public bool TryGetCosmeticAgent(Guid agentId, out Agent agent)
    {
        lock (gate)
            return cosmeticAgents.TryGetValue(agentId, out agent);
    }

    public bool TryGetCosmeticAgentId(Agent agent, out Guid agentId)
    {
        lock (gate)
        {
            bool found = cosmeticAgentInfo.TryGetValue(agent, out var info);
            agentId = info?.AgentId ?? Guid.Empty;
            return found;
        }
    }

    public bool TryGetCosmeticAgentInfo(
        Agent agent, out CoopAgentInfo agentInfo, out bool locallyControlled, out bool registered)
    {
        lock (gate)
        {
            agentInfo = null;
            bool found = agent != null && cosmeticAgentInfo.TryGetValue(agent, out agentInfo);
            locallyControlled = found && IsLocallyControlled(agentInfo);
            registered = found && AgentToInfo.ContainsKey(agent);
            return found;
        }
    }

    public void ForgetCosmeticAgent(Agent agent)
    {
        CoopAgentInfo info;
        lock (gate)
        {
            if (!cosmeticAgentInfo.TryGetValue(agent, out info)) return;
            cosmeticAgentInfo.Remove(agent);
            cosmeticAgents.Remove(info.AgentId);
        }
        CosmeticAgentForgotten?.Invoke(info.AgentId);
    }

    /// <inheritdoc/>
    public bool TryGetAgentInfo(string movementScopeId, ushort movementId, out CoopAgentInfo agentInfo)
    {
        if (string.IsNullOrEmpty(movementScopeId) || movementId == 0)
        {
            agentInfo = default;
            return false;
        }

        lock (gate)
        {
            return MovementIdToInfo.TryGetValue((movementScopeId, movementId), out agentInfo);
        }
    }

    /// <inheritdoc/>
    public bool TryGetHeroAgentInfo(Hero hero, out CoopAgentInfo agentInfo)
    {
        agentInfo = default;
        if (hero == null) return false;

        lock (gate)
        {
            foreach (var info in AgentToInfo.Values)
            {
                // Skip this agent if not the target hero
                if (info.RegisteredAgent.Character is not CharacterObject character
                    || !character.IsHero
                    || character.HeroObject != hero)
                {
                    continue;
                }

                agentInfo = info;
                return true;
            }
        }

        return false;
    }

    public bool IsLocallyControlled(Guid agentId)
    {
        lock (gate)
        {
            if (!IdToInfo.TryGetValue(agentId, out var stored))
                return false;

            return IsLocallyControlled(stored);
        }
    }

    public bool IsLocallyControlled(Agent agent)
    {
        lock (gate)
        {
            if (!AgentToInfo.TryGetValue(agent, out var stored))
                return false;

            return IsLocallyControlled(stored);
        }
    }

    private bool IsLocallyControlled(CoopAgentInfo info) => info.CurrentAuthority == controllerIdProvider.ControllerId;

    public bool RemoveController(string controllerId)
    {
        if (string.IsNullOrEmpty(controllerId))
        {
            Logger.Error($"{nameof(controllerId)} is null or empty.");
            return false;
        }

        List<CoopAgentInfo> controlledAgents;
        lock (gate)
        {
            if (!ControllerAgentMap.TryGetValue(controllerId, out controlledAgents))
                return false;

            foreach (var agentInfo in controlledAgents)
                RemoveRegistration(agentInfo);

            ControllerAgentMap.Remove(controllerId);
        }
        foreach (CoopAgentInfo agentInfo in controlledAgents)
            AgentRemoved?.Invoke(agentInfo);
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<CoopAgentInfo> GetAgents(string controllerId)
    {
        if (string.IsNullOrEmpty(controllerId))
        {
            Logger.Error($"{nameof(controllerId)} is null or empty.");
            return Array.Empty<CoopAgentInfo>();
        }

        lock (gate)
        {
            if (!ControllerAgentMap.TryGetValue(controllerId, out var agents))
                return Array.Empty<CoopAgentInfo>();

            // Snapshot under the lock — the underlying list can be mutated by register/remove.
            return agents.ToArray();
        }
    }

    /// <inheritdoc/>
    public void GetAgents(string controllerId, List<CoopAgentInfo> destination)
    {
        destination.Clear();
        if (string.IsNullOrEmpty(controllerId))
        {
            Logger.Error($"{nameof(controllerId)} is null or empty.");
            return;
        }

        lock (gate)
        {
            if (ControllerAgentMap.TryGetValue(controllerId, out var agents))
                destination.AddRange(agents);
        }
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetControllerIds()
    {
        lock (gate)
        {
            // Snapshot under the lock — the map can be mutated by register/remove/transfer.
            return ControllerAgentMap.Keys.ToArray();
        }
    }

    /// <inheritdoc/>
    public bool TryTransferAuthority(string controllerId, Guid agentId)
        => TryTransferAuthority(controllerId, agentId, authorityRevision: null);

    /// <inheritdoc/>
    public bool TryTransferAuthority(string controllerId, Guid agentId, long authorityRevision)
        => TryTransferAuthority(controllerId, agentId, (long?)authorityRevision);

    public bool TryReturnRetainedPlayer(string previousControllerId, string returningControllerId,
        Guid agentId, long previousRevision, Guid mountAgentId, long previousMountRevision)
    {
        if (string.IsNullOrEmpty(previousControllerId) || previousControllerId == returningControllerId
            || previousRevision < 0 || previousRevision == long.MaxValue
            || previousMountRevision < 0 || previousMountRevision == long.MaxValue) return false;

        return TryTransferRiderAuthority(returningControllerId, agentId, previousRevision + 1,
            mountAgentId, previousMountRevision + 1, previousControllerId);
    }

    public bool TryTransferRiderAuthority(string controllerId, Guid agentId, long revision, Guid mountId, long mountRevision)
        => TryTransferRiderAuthority(controllerId, agentId, revision, mountId, mountRevision, null);

    // Validate rider and mount under the same lock before relinquishing either authority.
    private bool TryTransferRiderAuthority(string controllerId, Guid agentId, long revision,
        Guid mountId, long mountRevision, string previousControllerId)
    {
        if (string.IsNullOrEmpty(controllerId) || agentId == Guid.Empty || mountId == agentId) return false;

        CoopAgentInfo changedRider;
        CoopAgentInfo changedMount = null;
        bool succeeded;
        lock (gate)
        {
            if (!CanTransfer(agentId, revision)
                || (mountId != Guid.Empty && !CanTransfer(mountId, mountRevision))) return false;
            succeeded = TryTransferAuthorityLocked(controllerId, agentId, revision, out changedRider);
            if (succeeded && mountId != Guid.Empty)
                succeeded = TryTransferAuthorityLocked(controllerId, mountId, mountRevision, out changedMount);
        }
        if (controllerId == controllerIdProvider.ControllerId)
        {
            if (changedRider != null) AgentBecameLocallyControlled?.Invoke(changedRider);
            if (changedMount != null) AgentBecameLocallyControlled?.Invoke(changedMount);
        }
        return succeeded;

        bool CanTransfer(Guid id, long targetRevision)
        {
            if (!IdToInfo.TryGetValue(id, out var info)) return false;
            if (targetRevision == info.AuthorityRevision) return info.CurrentAuthority == controllerId;
            // Recovered army plans can skip revisions. A retained hero must still belong to its previous holder.
            if (previousControllerId == null) return targetRevision > info.AuthorityRevision;
            return info.CurrentAuthority == previousControllerId && info.AuthorityRevision == targetRevision - 1;
        }
    }

    private bool TryTransferAuthority(string controllerId, Guid agentId, long? authorityRevision)
    {
        if (string.IsNullOrEmpty(controllerId))
        {
            Logger.Error($"{nameof(controllerId)} is null or empty.");
            return false;
        }

        if (agentId == Guid.Empty)
        {
            Logger.Error($"{nameof(agentId)} is empty.");
            return false;
        }

        if (authorityRevision < 0)
        {
            Logger.Error($"{nameof(authorityRevision)} is negative.");
            return false;
        }

        CoopAgentInfo changedAgent;
        lock (gate)
        {
            if (!TryTransferAuthorityLocked(controllerId, agentId, authorityRevision, out changedAgent))
                return false;
        }
        if (changedAgent != null && controllerId == controllerIdProvider.ControllerId)
            AgentBecameLocallyControlled?.Invoke(changedAgent);
        return true;
    }

    private bool TryTransferAuthorityLocked(string controllerId, Guid agentId, long? authorityRevision,
        out CoopAgentInfo changedAgent)
    {
        changedAgent = null;
        if (!IdToInfo.TryGetValue(agentId, out var agentInfo))
        {
            Logger.Warning("Failed to transfer authority: agent {AgentId} is not registered.", agentId);
            return false;
        }

        if (authorityRevision < agentInfo.AuthorityRevision)
        {
            Logger.Warning(
                "Failed to transfer authority for agent {AgentId}: revision {Revision} is older than {CurrentRevision}.",
                agentId,
                authorityRevision,
                agentInfo.AuthorityRevision);
            return false;
        }

        if (agentInfo.CurrentAuthority == controllerId)
        {
            if (authorityRevision > agentInfo.AuthorityRevision)
            {
                agentInfo.AuthorityRevision = authorityRevision.Value;
                agentInfo.ClearAuthoritativeEquipment();
            }
            return true;
        }

        // Prune empty entries to stay consistent with RemoveController, which drops the whole key.
        if (ControllerAgentMap.TryGetValue(agentInfo.CurrentAuthority, out var currentAgents))
        {
            currentAgents.Remove(agentInfo);
            if (currentAgents.Count == 0)
                ControllerAgentMap.Remove(agentInfo.CurrentAuthority);
        }

        agentInfo.CurrentAuthority = controllerId;
        agentInfo.AuthorityRevision = authorityRevision ?? agentInfo.AuthorityRevision + 1;
        agentInfo.ClearAuthoritativeEquipment();

        if (!ControllerAgentMap.TryGetValue(controllerId, out var newAgents))
        {
            newAgents = new();
            ControllerAgentMap[controllerId] = newAgents;
        }

        newAgents.Add(agentInfo);
        changedAgent = agentInfo;
        return true;
    }
}

public class CoopAgentInfo
{
    private AgentEquipmentData authoritativeEquipment;
    private bool hasAuthoritativeEquipment;
    private readonly HashSet<Guid> consumedSiegeGrants = new();
    private long siegeGrantRevision;
    private long siegeGrantAuthorityRevision;

    internal Guid SiegeEquipmentGrant { get; private set; }
    internal long SiegeEquipmentGrantRevision =>
        siegeGrantAuthorityRevision == AuthorityRevision ? siegeGrantRevision : 0;

    internal bool IsSiegeGrantConsumed(Guid grantId) => consumedSiegeGrants.Contains(grantId);

    internal void RecordSiegeGrant(Guid grantId, long? revision = null)
    {
        SiegeEquipmentGrant = grantId;
        if (revision.HasValue)
        {
            siegeGrantRevision = revision.Value;
            siegeGrantAuthorityRevision = AuthorityRevision;
        }
    }

    internal bool ConsumeSiegeGrant(Guid grantId)
    {
        if (grantId == Guid.Empty || !consumedSiegeGrants.Add(grantId)) return false;
        if (SiegeEquipmentGrant != grantId) return false;
        SiegeEquipmentGrant = Guid.Empty;
        return true;
    }

    internal volatile StandingPoint ReplicatedPilotPoint;

    // The registry's key for this entry. Once deleted only its managed members, like Character and Origin, are safe to read.
    internal Agent RegisteredAgent { get; }

    /// <summary>
    /// The registered agent, or null once the engine deleted it. A deleted agent shares its native pointer with whatever
    /// reuses its slot, so even its <c>IsActive</c> reads the new agent.
    /// </summary>
    public Agent Agent => RegisteredAgent?._isDeleted == true ? null : RegisteredAgent;

    /// <summary>Whether this is a horse. A deleted one is told apart by having no character.</summary>
    public bool IsMount => Agent?.IsMount ?? (RegisteredAgent?.Character == null);
    public Guid AgentId { get; }
    public ushort MovementId { get; }
    public string OriginalOwner { get; }
    public string MovementScopeId { get; }
    public string CurrentAuthority { get; internal set; }
    public long AuthorityRevision { get; internal set; }

    // Whether this client already ran the fleeing side effects of the owner's current panic.
    internal bool PanicNotified { get; set; }

    // Clear both together, or this client ignores the agent's next panic.
    internal void EndPanic()
    {
        Agent.IsRunningAway = false;
        PanicNotified = false;
    }

    internal void RecordAuthoritativeEquipment(AgentEquipmentData equipment)
    {
        authoritativeEquipment = equipment;
        hasAuthoritativeEquipment = true;
    }

    internal bool TryGetAuthoritativeEquipment(out AgentEquipmentData equipment)
    {
        equipment = authoritativeEquipment;
        return hasAuthoritativeEquipment;
    }

    internal void ClearAuthoritativeEquipment()
    {
        authoritativeEquipment = default;
        hasAuthoritativeEquipment = false;
    }

    internal CoopAgentInfo(
        string currentAuthority,
        string originalOwner,
        string movementScopeId,
        Agent agent,
        Guid agentId,
        ushort movementId,
        long authorityRevision = 0)
    {
        OriginalOwner = originalOwner;
        MovementScopeId = movementScopeId;
        CurrentAuthority = currentAuthority;
        RegisteredAgent = agent;
        AgentId = agentId;
        MovementId = movementId;
        AuthorityRevision = authorityRevision;
    }
}
