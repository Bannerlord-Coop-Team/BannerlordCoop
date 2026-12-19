using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations;
using GameInterface.Services.MapEvents;
using LiteNetLib;
using Missions.Agents;
using Missions.Agents.Packets;
using Missions.Battles;
using Missions.Messages;
using Missions.Services.Network;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using AgentControllerType = TaleWorlds.Core.AgentControllerType;

namespace Missions.Agents.Handlers;

public interface IAgentMovementHandler : IPacketHandler, IDisposable
{
    /// <summary>
    /// [Game thread] Capture owned agents' continuous movement state and send it to peers.
    /// </summary>
    void PollMovement(float dt);

    MovementRateSnapshot MovementRate { get; }

    int AvailableOutgoingMovementBytes { get; }

    /// <summary>Each recipient's effective movement ceiling (diagnostics).</summary>
    IReadOnlyDictionary<string, double> RouteMovementBytesPerSecond { get; }

    void Configure(MovementCadenceProfile profile);

    bool TrySetForcedBulkHz(int? hz, out string error);

    /// <summary>
    /// Owned agents the seam places on a hull send hull-local poses and received ones rebase on the resolved local hull; null
    /// turns it off.
    /// </summary>
    void ConfigureShipDeck(IShipDeckSeam seam);

    /// <summary>Owned agents seated at a ship station send no world movement; null turns it off.</summary>
    void ConfigureStationSeats(IShipStationSeats seats);

    /// <summary>[Game thread] Drops the puppet's buffered movement target, so a station or other driver owns its pose. A
    /// puppet running without its target frame has its movement input cleared, so call this before that driver writes input.</summary>
    void ForgetMovementTarget(Agent agent);

    /// <summary>[Game thread] The naval deck counters (diagnostics).</summary>
    object InspectShipDecks();

    /// <summary>Per-mission deck diagnostics and DEBUG receiver rejection control.</summary>
    INavalDeckMovementProbe DeckMovementProbe { get; }

    bool TrySetForcedReceiverCapHz(int? hz, out string error);

    /// <summary>Per-frame position smoother for received puppets; ticked by CoopMissionController.OnMissionTick.</summary>
    IAgentPositionInterpolator Interpolator { get; }

    /// <summary>Replays authoritative synthetic mount turns after native agent processing.</summary>
    void ReplaySyntheticMountTurnAnimationsAfterNativeTick();

    /// <summary>Receive side for masterless-horse movement (<see cref="MountMovementPacket"/>); the send side
    /// is this handler's movement tick. Exposed so the packet flow is reachable in tests.</summary>
    IPacketHandler MountMovementApplier { get; }
}

#if DEBUG
internal interface IAgentMovementDebugControl
{
    int InitialConfiguredBulkHz { get; }

    bool SyntheticReceivePressureActive { get; }

    float SyntheticReceivePressureRemainingSeconds { get; }

    bool TrySetSyntheticReceivePressure(
        float durationSeconds,
        double queueMilliseconds,
        double applyMilliseconds,
        int snapshots,
        out string error);

    void ClearSyntheticReceivePressure();

    /// <summary>Benchmark A/B switch for distance-banded send rates; on by default, per mission.</summary>
    bool DistanceBandsEnabled { get; set; }
}
#endif

public partial class AgentMovementHandler : IAgentMovementHandler
#if DEBUG
    , IAgentMovementDebugControl
#endif
{
    private static readonly ILogger Logger = LogManager.GetLogger<AgentMovementHandler>();

    // Preserve the former 80-poll window at 40 Hz as a cadence-independent two-second animation.
    private const float SyntheticMountTurnDurationSeconds = 2f;
    private const int RemoteSyntheticMountTurnClearGraceFrames = 3;
    private const float UseActionBlendPeriod = -0.2f;

    private const float PositionDeltaThresholdSq = 0.0001f;
    private const float DirectionDeltaThresholdSq = 0.0001f;
    private const float SpeedDeltaThreshold = 0.01f;
    private const float AnimationProgressDeltaThreshold = 0.001f;
    private const float ForcedSyncIntervalSeconds = 0.25f;
    private const float PopulationSampleIntervalSeconds = 1f;
    private const float CadenceEpsilonSeconds = 0.0001f;

    private readonly IPacketManager packetManager;
    private readonly IBattleNetwork client;
    private readonly IMessageBroker messageBroker;
    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IMovementBatchSender movementBatchSender;
    private readonly IPuppetMountStateRepairer puppetMountStateRepairer;
    private readonly IAgentVisualActionAccessor visualActionAccessor;
    private readonly IMovementRateController movementRateController;
    private readonly IMovementPriorityScheduler movementPriorityScheduler;
    private readonly IMovementDistanceBands distanceBands;
    private readonly IMissionContext missionContext;
    private readonly ILocationNpcAuthorityState locationAuthorityState;
    private readonly IRelayNetwork relayNetwork;
    // A puppet's horse, remembered when its owner dismounts, so a later re-mount can put it back on the
    // same one. Touched only on the game thread (inside HandlePacket's apply), so no lock; per-mission
    // (this handler is transient), so it can't leak across missions.
    private readonly Dictionary<Agent, Agent> _dismountedHorses = new Dictionary<Agent, Agent>();

    // Vanilla can rotate a stopped AI mount's facing without selecting a turn action.
    private readonly Dictionary<Agent, Vec2> _lastMountDirections = new Dictionary<Agent, Vec2>();
    private readonly Dictionary<Agent, SyntheticMountTurnState> _syntheticMountTurns =
        new Dictionary<Agent, SyntheticMountTurnState>();
    private readonly List<Agent> _completedSyntheticMountTurns =
        new List<Agent>();
    private readonly Dictionary<Agent, RemoteSyntheticMountTurnState> _remoteSyntheticMountTurns =
        new Dictionary<Agent, RemoteSyntheticMountTurnState>();
    private readonly List<Agent> _completedRemoteSyntheticMountTurns =
        new List<Agent>();

    private sealed class SyntheticMountTurnState
    {
        public readonly int Direction;
        public readonly Agent Rider;
        public readonly int ActionIndex;
        public readonly AgentControllerType OriginalController;
        public float ElapsedSeconds;

        public SyntheticMountTurnState(
            int direction,
            Agent rider,
            int actionIndex,
            AgentControllerType originalController)
        {
            Direction = direction;
            Rider = rider;
            ActionIndex = actionIndex;
            OriginalController = originalController;
        }

        public float Progress =>
            Math.Min(0.99f, ElapsedSeconds / SyntheticMountTurnDurationSeconds);
    }

    private sealed class RemoteSyntheticMountTurnState
    {
        public readonly int Direction;
        public readonly int ActionIndex;
        public float Progress;
        public int FramesSinceUpdate;
        public bool ClearRequested;

        public RemoteSyntheticMountTurnState(
            int direction,
            int actionIndex,
            float progress)
        {
            Direction = direction;
            ActionIndex = actionIndex;
            Progress = progress;
        }
    }

    private sealed class LastSentMovementState
    {
        public AgentData AgentData;
        public AgentMountData MountData;
        public bool IsMount;
        public float LastSentTime;
        // The latest band for this recipient, reclassified on every check, not only on send.
        public MovementDistanceBand DistanceBand;
    }

    private sealed class RecipientMovementState
    {
        // A slower recipient must compare against the last absolute snapshot it actually received.
        public readonly Dictionary<Guid, LastSentMovementState> LastSentMovement =
            new Dictionary<Guid, LastSentMovementState>();
        public readonly Dictionary<Guid, float> MovementPendingSince =
            new Dictionary<Guid, float>();
        public bool HasBulkPoll;
        public double LastBulkSlot;
        public double LastBulkDueTime;
        public readonly ReusableMovementBatches<AgentData> Movement =
            new ReusableMovementBatches<AgentData>();
        public readonly ReusableMovementBatches<AgentData> PriorityMovement =
            new ReusableMovementBatches<AgentData>(isPriority: true);
        public readonly ReusableMovementBatches<AgentMountData> MountMovement =
            new ReusableMovementBatches<AgentMountData>();
    }

    private sealed class ReusableMovementBatches<T>
    {
        public readonly Dictionary<string, MovementBatch<T>> Compact =
            new Dictionary<string, MovementBatch<T>>();
        public MovementBatch<T> Legacy;
        private readonly bool isPriority;

        public ReusableMovementBatches(bool isPriority = false)
        {
            this.isPriority = isPriority;
        }

        public MovementBatch<T> GetOrCreate(CoopAgentInfo agentInfo)
        {
            if (agentInfo.MovementId == 0)
            {
                if (Legacy != null)
                    return Legacy;

                Legacy = new MovementBatch<T>(null, isPriority);
                return Legacy;
            }

            if (!Compact.TryGetValue(
                    agentInfo.MovementScopeId,
                    out MovementBatch<T> batch))
            {
                batch = new MovementBatch<T>(
                    agentInfo.MovementScopeId,
                    isPriority);
                Compact.Add(agentInfo.MovementScopeId, batch);
            }
            return batch;
        }

        public void Clear()
        {
            Legacy?.Clear();
            foreach (MovementBatch<T> batch in Compact.Values)
                batch.Clear();
        }
    }

    private readonly struct MountIdentity : IEquatable<MountIdentity>
    {
        public readonly ushort MovementId;
        public readonly string IdentityScopeId;
        public readonly Guid AgentId;

        public MountIdentity(
            string riderIdentityScopeId,
            AgentMountData mountData)
        {
            MovementId = mountData?.MountMovementId ?? 0;
            IdentityScopeId = MovementId == 0
                ? null
                : mountData.MountIdentityScopeId ?? riderIdentityScopeId;
            AgentId = MovementId == 0
                ? mountData?.MountAgentId ?? Guid.Empty
                : Guid.Empty;
        }

        public bool Equals(MountIdentity other)
        {
            return MovementId == other.MovementId &&
                   AgentId == other.AgentId &&
                   string.Equals(
                       IdentityScopeId,
                       other.IdentityScopeId,
                       StringComparison.Ordinal);
        }

        public override bool Equals(object obj) =>
            obj is MountIdentity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = MovementId.GetHashCode();
                hash = (hash * 397) ^ AgentId.GetHashCode();
                hash = (hash * 397) ^
                    (IdentityScopeId == null
                        ? 0
                        : StringComparer.Ordinal.GetHashCode(
                            IdentityScopeId));
                return hash;
            }
        }
    }

    private sealed class ResolvedMountIdentity
    {
        public MountIdentity Identity;
        public Agent Mount;
    }

    private readonly struct CapturedMovement
    {
        public readonly CoopAgentInfo AgentInfo;
        public readonly AgentData AgentData;
        public readonly AgentMountData MountData;
        public readonly bool IsMount;
        public readonly bool IsPriority;

        public float Speed => IsMount ? MountData.MountSpeed : AgentData.Speed;
        // A loose horse's own stream, or a rider's, which carries the ridden horse's pose.
        public bool CarriesHorse => IsMount || AgentData.MountData != null;

        public CapturedMovement(
            CoopAgentInfo agentInfo,
            AgentData agentData,
            bool isPriority)
        {
            AgentInfo = agentInfo;
            AgentData = agentData;
            MountData = null;
            IsMount = false;
            IsPriority = isPriority;
        }

        public CapturedMovement(
            CoopAgentInfo agentInfo,
            AgentMountData mountData,
            bool isPriority)
        {
            AgentInfo = agentInfo;
            AgentData = default;
            MountData = mountData;
            IsMount = true;
            IsPriority = isPriority;
        }
    }

    private readonly struct ReceivedMovement
    {
        public readonly string IdentityScopeId;
        public readonly ushort CompactId;
        public readonly Guid CanonicalId;
        public readonly bool UsesCompactId;
        public readonly long AuthorityRevision;
        public readonly long SampleSequence;
        public readonly AgentData Data;
        public readonly AgentMountData MountData;
        public readonly bool IsMount;

        public ReceivedMovement(
            string identityScopeId,
            ushort compactId,
            Guid canonicalId,
            bool usesCompactId,
            AgentData data,
            long authorityRevision,
            long sampleSequence)
        {
            IdentityScopeId = identityScopeId;
            CompactId = compactId;
            CanonicalId = canonicalId;
            UsesCompactId = usesCompactId;
            AuthorityRevision = authorityRevision;
            SampleSequence = sampleSequence;
            Data = data;
            MountData = null;
            IsMount = false;
        }

        public ReceivedMovement(
            string identityScopeId,
            ushort compactId,
            Guid canonicalId,
            bool usesCompactId,
            AgentMountData mountData,
            long authorityRevision,
            long sampleSequence)
        {
            IdentityScopeId = identityScopeId;
            CompactId = compactId;
            CanonicalId = canonicalId;
            UsesCompactId = usesCompactId;
            AuthorityRevision = authorityRevision;
            SampleSequence = sampleSequence;
            Data = default;
            MountData = mountData;
            IsMount = true;
        }
    }

    // Reused by every recipient send: the capture indexes due for the recipient, sorted by their keys in captureKeys.
    private readonly List<int> prioritizedCaptures = new List<int>();
    private MovementPriorityKey[] captureKeys = Array.Empty<MovementPriorityKey>();
    private readonly Comparison<int> compareCaptureKeys;
    private readonly Dictionary<string, RecipientMovementState> recipientMovementStates =
        new Dictionary<string, RecipientMovementState>(StringComparer.Ordinal);
    private readonly Dictionary<Agent, ResolvedMountIdentity> resolvedMountIdentities =
        new Dictionary<Agent, ResolvedMountIdentity>();
    private readonly Dictionary<Guid, (CoopAgentInfo Registration, string Authority, long Revision, long Sequence)>
        receivedMovementSequences = new Dictionary<Guid, (CoopAgentInfo, string, long, long)>();
    private long sampleSequence;
    private float totalSimulationTime = 0f;

    // Per-frame position smoothing for received puppets. Fed the latest target on each packet apply (below) and
    // ticked from CoopMissionController.OnMissionTick, so the ease is decoupled from the bursty poll cadence.
    private readonly AgentPositionInterpolator _interpolator;
    public IAgentPositionInterpolator Interpolator => _interpolator;

    // Masterless-horse movement receive side. Owned here (registered/removed with this handler) so both
    // movement streams share one deterministic lifecycle; PollMovement is its send side.
    private readonly MountMovementApplier _mountMovementApplier;
    public IPacketHandler MountMovementApplier => _mountMovementApplier;

    // Dispose is called deterministically on mission teardown (CoopMissionController.OnEndMissionInternal); this
    // guards against a second call (the GC finalizer, or the DI scope also disposing this transient handler).
    private bool _disposed;
    private float bulkPollElapsed;
    // Total frame time, summed in double every frame and read at bulk polls for per-peer cadence. A float sum rounds and
    // drifts, which would let a send through a few ns early and put one more than the cap allows into a second.
    private double cadenceClockSeconds;
    private float priorityPollElapsed;
    private float bulkSampleElapsed;
    private float prioritySampleElapsed;
    private float populationSampleElapsed;
    private bool firstMovementPoll = true;
    private bool firstPopulationSample = true;
    private int bulkRecipientSendOffset;
    private int priorityRecipientSendOffset;
    private string sharedBudgetReservedControllerId;
    private int sharedBudgetReservedBytes;
    private bool sharedBudgetReservationIsPriority;

    // Per-tick scratch reused across polls so a bulk tick doesn't reallocate lists sized to every owned agent.
    // Only the game thread polls movement, and ClearTickBuffers empties them after every poll.
    private readonly List<CoopAgentInfo> ownedAgents = new List<CoopAgentInfo>();
    private readonly List<CapturedMovement> capturedMovements = new List<CapturedMovement>();
    private readonly HashSet<Guid> broadcastAgentIds = new HashSet<Guid>();
    private readonly List<string> recipientIds = new List<string>();
    private readonly HashSet<Guid> staleAgentIds = new HashSet<Guid>();
#if DEBUG
    private int initialConfiguredBulkHz;
    private float syntheticReceivePressureRemainingSeconds;
    private double syntheticReceiveQueueMilliseconds;
    private double syntheticReceiveApplyMilliseconds;
    private int syntheticReceiveSnapshots;
    private bool distanceBandsEnabled = true;
#endif

    public AgentMovementHandler(
        IBattleNetwork client,
        IPacketManager packetManager,
        IMessageBroker messageBroker,
        INetworkAgentRegistry agentRegistry,
        IControllerIdProvider controllerIdProvider,
        IMovementBatchSender movementBatchSender,
        IPuppetMountStateRepairer puppetMountStateRepairer,
        IAgentVisualActionAccessor visualActionAccessor,
        IMovementRateController movementRateController,
        IMovementPriorityScheduler movementPriorityScheduler,
        IMovementDistanceBands distanceBands,
        IMissionContext missionContext,
        INavalDeckMovementProbe deckMovementProbe,
        ILocationNpcAuthorityState locationAuthorityState,
        IRelayNetwork relayNetwork = null)
    {
        if (movementRateController == null) throw new ArgumentNullException(nameof(movementRateController));
        if (movementPriorityScheduler == null) throw new ArgumentNullException(nameof(movementPriorityScheduler));
        if (missionContext == null) throw new ArgumentNullException(nameof(missionContext));

        Logger.Verbose("Creating {handlerType}", typeof(AgentMovementHandler));

        this.packetManager = packetManager;
        this.client = client;
        this.messageBroker = messageBroker;
        this.agentRegistry = agentRegistry;
        this.controllerIdProvider = controllerIdProvider;
        this.movementBatchSender = movementBatchSender;
        this.puppetMountStateRepairer = puppetMountStateRepairer;
        this.visualActionAccessor = visualActionAccessor;
        this.movementRateController = movementRateController;
        this.movementPriorityScheduler = movementPriorityScheduler;
        this.distanceBands = distanceBands;
        compareCaptureKeys = (left, right) =>
            movementPriorityScheduler.Compare(captureKeys[left], captureKeys[right]);
        this.missionContext = missionContext;
        DeckMovementProbe = deckMovementProbe;
        this.locationAuthorityState = locationAuthorityState;
        this.relayNetwork = relayNetwork;
        _interpolator = new AgentPositionInterpolator(agentRegistry, locationAuthorityState);
        // Server-mediated membership. A peer entering is the cue to clear any STALE party it left behind
        // on a missed disconnect (so its rejoin re-spawns clean); a leave/disconnect releases its party.
        this.messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_PeerEntered);
        this.messageBroker.Subscribe<MissionPeerLeft>(Handle_PeerLeft);
        this.messageBroker.Subscribe<MissionPeerDisconnected>(Handle_PeerDisconnected);

        this.packetManager.RegisterPacketHandler(this);

        _mountMovementApplier = new MountMovementApplier(
            agentRegistry,
            _interpolator,
            puppetMountStateRepairer,
            UpdateRemoteSyntheticMountTurn,
            QueueMountMovement);
        this.packetManager.RegisterPacketHandler(_mountMovementApplier);
    }

    // Safety net only: with deterministic disposal on mission end the finalizer is suppressed and never runs.
    ~AgentMovementHandler()
    {
        Dispose();
    }

    /// <summary>
    /// Deterministic teardown, called from <c>CoopMissionController.OnEndMissionInternal</c> at the start of the
    /// leave path. Detaches from the packet manager and message broker. Idempotent — safe if the GC finalizer or
    /// the DI scope disposes this handler again.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Logger.Verbose("Disposing {handlerType}", typeof(AgentMovementHandler));

        _interpolator.Clear();
        _lastMountDirections.Clear();
        _syntheticMountTurns.Clear();
        _completedSyntheticMountTurns.Clear();
        _remoteSyntheticMountTurns.Clear();
        _completedRemoteSyntheticMountTurns.Clear();

        _dismountedHorses.Clear();
        resolvedMountIdentities.Clear();
        receivedMovementSequences.Clear();
        recipientMovementStates.Clear();
        ConfigureShipDeck(null);
        ConfigureStationSeats(null);

        movementBatchSender.Clear();
        movementRateController.Dispose();

        packetManager.RemovePacketHandler(this);
        packetManager.RemovePacketHandler(_mountMovementApplier);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_PeerEntered);
        messageBroker.Unsubscribe<MissionPeerLeft>(Handle_PeerLeft);
        messageBroker.Unsubscribe<MissionPeerDisconnected>(Handle_PeerDisconnected);

        // Disposed explicitly, so the finalizer no longer needs to run.
        GC.SuppressFinalize(this);
    }

    public PacketType PacketType => PacketType.Movement;

    public MovementRateSnapshot MovementRate => movementRateController.Snapshot;

    public int AvailableOutgoingMovementBytes => movementBatchSender.AvailableOutgoingBytes;

    public IReadOnlyDictionary<string, double> RouteMovementBytesPerSecond =>
        movementBatchSender.GetRouteBytesPerSecond();

    public void Configure(MovementCadenceProfile profile)
    {
        movementRateController.Configure(profile);
#if DEBUG
        initialConfiguredBulkHz = movementRateController.Snapshot.BulkHz;
#endif
    }

    public bool TrySetForcedBulkHz(int? hz, out string error) =>
        movementRateController.TrySetForcedBulkHz(hz, out error);

    public bool TrySetForcedReceiverCapHz(int? hz, out string error) =>
        movementRateController.TrySetForcedReceiverCapHz(hz, out error);

#if DEBUG
    int IAgentMovementDebugControl.InitialConfiguredBulkHz => initialConfiguredBulkHz;

    bool IAgentMovementDebugControl.DistanceBandsEnabled
    {
        get => distanceBandsEnabled;
        set => distanceBandsEnabled = value;
    }

    bool IAgentMovementDebugControl.SyntheticReceivePressureActive =>
        syntheticReceivePressureRemainingSeconds > 0f;

    float IAgentMovementDebugControl.SyntheticReceivePressureRemainingSeconds =>
        syntheticReceivePressureRemainingSeconds;

    bool IAgentMovementDebugControl.TrySetSyntheticReceivePressure(
        float durationSeconds,
        double queueMilliseconds,
        double applyMilliseconds,
        int snapshots,
        out string error)
    {
        if (MovementRate.Profile != MovementCadenceProfile.Battle)
        {
            error = "Synthetic receive pressure is only available in adaptive battle missions.";
            return false;
        }
        if (float.IsNaN(durationSeconds) || float.IsInfinity(durationSeconds) ||
            durationSeconds < 0.5f || durationSeconds > 30f)
        {
            error = "Duration must be from 0.5 through 30 seconds.";
            return false;
        }
        if (double.IsNaN(queueMilliseconds) || double.IsInfinity(queueMilliseconds) ||
            double.IsNaN(applyMilliseconds) || double.IsInfinity(applyMilliseconds) ||
            queueMilliseconds < 0d || queueMilliseconds > 10000d ||
            applyMilliseconds < 0d || applyMilliseconds > 1000d ||
            snapshots < 1 || snapshots > 10000)
        {
            error = "Queue/apply milliseconds or snapshot count is outside the supported range.";
            return false;
        }

        syntheticReceivePressureRemainingSeconds = durationSeconds;
        syntheticReceiveQueueMilliseconds = queueMilliseconds;
        syntheticReceiveApplyMilliseconds = applyMilliseconds;
        syntheticReceiveSnapshots = snapshots;
        error = null;
        return true;
    }

    void IAgentMovementDebugControl.ClearSyntheticReceivePressure()
    {
        syntheticReceivePressureRemainingSeconds = 0f;
        syntheticReceiveQueueMilliseconds = 0d;
        syntheticReceiveApplyMilliseconds = 0d;
        syntheticReceiveSnapshots = 0;
    }

    private void ReportSyntheticReceivePressure(float elapsedSeconds)
    {
        if (syntheticReceivePressureRemainingSeconds <= 0f) return;

        movementRateController.ReportReceive(
            syntheticReceiveQueueMilliseconds,
            syntheticReceiveApplyMilliseconds,
            syntheticReceiveSnapshots);
        syntheticReceivePressureRemainingSeconds = Math.Max(
            0f,
            syntheticReceivePressureRemainingSeconds - elapsedSeconds);
    }
#endif

    // Capture every locally authoritative agent once, then apply per-recipient cadence and delta history.
    public void PollMovement(float dt)
    {
        if (_disposed || Mission.Current == null) return;

        UpdateLocalFocusAgent();
        movementBatchSender.BeginFrame(dt);
        totalSimulationTime += dt;
#if DEBUG
        ReportSyntheticReceivePressure(Math.Max(0f, dt));
#endif
        MovementCadence rate = movementRateController.AdvanceFrame(dt);
        float elapsedSeconds = Math.Max(0f, dt);
        cadenceClockSeconds += elapsedSeconds;
        bulkPollElapsed += elapsedSeconds;
        priorityPollElapsed += elapsedSeconds;
        bulkSampleElapsed += elapsedSeconds;
        prioritySampleElapsed += elapsedSeconds;
        populationSampleElapsed += elapsedSeconds;

        float bulkInterval = 1f / rate.BulkHz;
        float priorityInterval = 1f / rate.PriorityHz;
        bool authoritativeAgentsDue = firstMovementPoll || bulkPollElapsed >= bulkInterval;
        bool priorityAgentDue = firstMovementPoll || priorityPollElapsed >= priorityInterval;
        if (!authoritativeAgentsDue && !priorityAgentDue) return;

        bool samplePopulation = authoritativeAgentsDue &&
            (firstPopulationSample ||
                populationSampleElapsed >= PopulationSampleIntervalSeconds);

        float elapsedSinceBulkSample = bulkSampleElapsed;
        float elapsedSincePrioritySample = prioritySampleElapsed;
        if (authoritativeAgentsDue)
        {
            bulkPollElapsed = firstMovementPoll ? 0f : bulkPollElapsed % bulkInterval;
            bulkSampleElapsed = 0f;
        }
        if (priorityAgentDue)
        {
            priorityPollElapsed = firstMovementPoll ? 0f : priorityPollElapsed % priorityInterval;
            prioritySampleElapsed = 0f;
        }
        if (samplePopulation)
        {
            populationSampleElapsed = firstPopulationSample
                ? 0f
                : populationSampleElapsed % PopulationSampleIntervalSeconds;
            firstPopulationSample = false;
        }
        firstMovementPoll = false;

        IReadOnlyCollection<CoopAgentInfo> agents;
        if (authoritativeAgentsDue)
        {
            agentRegistry.GetAgents(controllerIdProvider.ControllerId, ownedAgents);
            agents = ownedAgents;
        }
        else
        {
            agents = GetPriorityAgents();
        }
        IReadOnlyCollection<string> recipients = missionContext.ControllersInMission;
        long startedAt = Stopwatch.GetTimestamp();
        MovementTrafficFrame traffic;
        try
        {
            traffic = PollMovementAgents(
                agents,
                recipients,
                authoritativeAgentsDue,
                priorityAgentDue,
                samplePopulation,
                elapsedSinceBulkSample,
                elapsedSincePrioritySample,
                rate.BulkHz);
        }
        finally
        {
            ClearTickBuffers();
        }
        movementRateController.ReportSend(
            ElapsedMilliseconds(startedAt),
            traffic,
            authoritativeAgentsDue);
    }

    private void UpdateLocalFocusAgent()
    {
        Agent mainAgent = Agent.Main;
        Guid? focusAgentId = null;
        if (mainAgent != null &&
            agentRegistry.TryGetAgentInfo(mainAgent, out CoopAgentInfo focusInfo) &&
            focusInfo.CurrentAuthority == controllerIdProvider.ControllerId)
        {
            focusAgentId = focusInfo.AgentId;
        }

        movementRateController.SetLocalFocusAgent(focusAgentId);
    }

    // Clear zeroes the used slots, so no Agent or CoopAgentInfo reference outlives the tick that captured it.
    private void ClearTickBuffers()
    {
        ownedAgents.Clear();
        capturedMovements.Clear();
        broadcastAgentIds.Clear();
        recipientIds.Clear();
        staleAgentIds.Clear();
    }

    // Capacity of each reused list and the number of entries left in all five buffers, for the buffer reuse tests.
    internal (int OwnedAgents, int Captured, int RecipientIds, int Retained) GetBufferState() =>
        (ownedAgents.Capacity,
            capturedMovements.Capacity,
            recipientIds.Capacity,
            ownedAgents.Count + capturedMovements.Count + broadcastAgentIds.Count +
                recipientIds.Count + staleAgentIds.Count);

    private IReadOnlyCollection<CoopAgentInfo> GetPriorityAgents()
    {
        Agent mainAgent = Agent.Main;
        if (mainAgent == null ||
            !agentRegistry.TryGetAgentInfo(mainAgent, out CoopAgentInfo agentInfo) ||
            agentInfo.CurrentAuthority != controllerIdProvider.ControllerId)
        {
            return Array.Empty<CoopAgentInfo>();
        }

        return new[] { agentInfo };
    }

    // Authoritative-agent ticks walk every agent controlled by this peer; priority-only ticks sample Agent.Main.
    private MovementTrafficFrame PollMovementAgents(
        IReadOnlyCollection<CoopAgentInfo> agentInfos,
        IReadOnlyCollection<string> recipients,
        bool includeAuthoritativeAgents,
        bool includePriorityAgent,
        bool samplePopulation,
        float bulkSampleElapsed,
        float prioritySampleElapsed,
        int bulkHz)
    {
        // One sequence identifies this capture across recipients, priorities, and packet fragments.
        sampleSequence++;
        int activeLocallyControlledAgents = 0;

        foreach (CoopAgentInfo agentInfo in agentInfos)
        {
            Agent agent = agentInfo.Agent;
            // Skip agents whose native object is already gone (dead/removed but not yet deregistered):
            // building the snapshot calls into the agent, which can access-violate after native teardown.
            if (agent == null || agent.Mission == null || !agent.IsActive()) continue;
            if (samplePopulation)
                activeLocallyControlledAgents++;

            EnsureLocallyDrivenMountController(agent);
            if (!ShouldBroadcastMovement(agent)) continue;
            bool isPriority = ReferenceEquals(agent, Agent.Main);
            if (includeAuthoritativeAgents)
                broadcastAgentIds.Add(agentInfo.AgentId);
            if ((isPriority && !includePriorityAgent) ||
                (!isPriority && !includeAuthoritativeAgents))
                continue;
            float sampleElapsed = isPriority
                ? prioritySampleElapsed
                : bulkSampleElapsed;

            if (agent.IsMount)
            {
                int turnDirection = EnsureStationaryMountTurnAnimation(
                    agent,
                    sampleElapsed,
                    out int turnActionIndex,
                    out float turnProgress,
                    out bool syntheticTurn);
                var mountData = new AgentMountData(
                    agent,
                    mountAction0TurnDirection: turnDirection == AgentMountData.NoTurn
                        ? (int?)null
                        : turnDirection,
                    mountAction0TurnActionIndex: turnDirection == AgentMountData.NoTurn
                        ? (int?)null
                        : turnActionIndex,
                    mountAction0TurnProgress: turnDirection == AgentMountData.NoTurn
                        ? (float?)null
                        : turnProgress,
                    mountAction0IsSyntheticTurn: syntheticTurn);

                capturedMovements.Add(
                    new CapturedMovement(agentInfo, mountData, isPriority));
            }
            else
            {
                GetRegisteredMountIdentity(
                    agent,
                    agentInfo.MovementScopeId,
                    out ushort mountMovementId,
                    out string mountIdentityScopeId,
                    out Guid mountAgentId,
                    out long? mountAuthorityRevision);
                Agent mount = agent.MountAgent;
                int turnDirection = EnsureStationaryMountTurnAnimation(
                    mount,
                    sampleElapsed,
                    out int turnActionIndex,
                    out float turnProgress,
                    out bool syntheticTurn);
                var agentData = new AgentData(
                    agent,
                    mountMovementId,
                    mountIdentityScopeId,
                    mountAgentId,
                    turnDirection == AgentMountData.NoTurn ? (int?)null : turnDirection,
                    turnDirection == AgentMountData.NoTurn ? (int?)null : turnActionIndex,
                    turnDirection == AgentMountData.NoTurn ? (float?)null : turnProgress,
                    mountAction0IsSyntheticTurn: syntheticTurn,
                    mountAuthorityRevision: mountAuthorityRevision);
                CaptureDeck(agentInfo, ref agentData);

                capturedMovements.Add(
                    new CapturedMovement(agentInfo, agentData, isPriority));
            }
        }

        if (samplePopulation)
            movementRateController.ReportPopulation(
                CountActiveMissionAgents(),
                activeLocallyControlledAgents);
        if (includeAuthoritativeAgents)
            RemoveStaleLocalState();

        var traffic = new MovementTrafficFrame();
        foreach (string recipientId in recipients)
        {
            if (!string.IsNullOrEmpty(recipientId) &&
                recipientId != controllerIdProvider.ControllerId)
            {
                recipientIds.Add(recipientId);
            }
        }

        int reservedRecipient = string.IsNullOrEmpty(sharedBudgetReservedControllerId)
            ? -1
            : recipientIds.IndexOf(sharedBudgetReservedControllerId);
        if (!string.IsNullOrEmpty(sharedBudgetReservedControllerId) &&
            reservedRecipient < 0)
        {
            ClearSharedBudgetReservation();
        }
        if (reservedRecipient >= 0 &&
            (movementBatchSender.AvailableOutgoingBytes < sharedBudgetReservedBytes ||
                (sharedBudgetReservationIsPriority
                    ? !includePriorityAgent
                    : !includeAuthoritativeAgents)))
        {
            return traffic;
        }

        int recipientOffset = includeAuthoritativeAgents
            ? bulkRecipientSendOffset
            : priorityRecipientSendOffset;
        int startRecipient = reservedRecipient >= 0
            ? reservedRecipient
            : recipientIds.Count == 0
                ? 0
                : recipientOffset % recipientIds.Count;
        int? lastBulkSendingRecipient = null;
        int? lastPrioritySendingRecipient = null;
        int? bulkBlockedRecipient = null;
        int? priorityBlockedRecipient = null;
        for (int recipientIndex = 0; recipientIndex < recipientIds.Count; recipientIndex++)
        {
            int routedRecipientIndex = (startRecipient + recipientIndex) % recipientIds.Count;
            string recipientId = recipientIds[routedRecipientIndex];
            RecipientMovementState recipient = GetOrCreateRecipientState(recipientId);
            bool recipientBulkDue = includeAuthoritativeAgents &&
                IsRecipientBulkDue(
                    recipient,
                    movementRateController.GetReceiverCapHz(recipientId),
                    bulkHz);
            bool reservedRoute = string.Equals(
                recipientId,
                sharedBudgetReservedControllerId,
                StringComparison.Ordinal);
            if (reservedRoute &&
                !sharedBudgetReservationIsPriority &&
                !recipientBulkDue)
            {
                return traffic;
            }
            if (!recipientBulkDue && !includePriorityAgent) continue;

            MovementTrafficFrame recipientTraffic = SendMovementToRecipient(
                recipientId,
                recipient,
                capturedMovements,
                recipientBulkDue,
                includePriorityAgent,
                out MovementSendPairResult sendResult);
            traffic = traffic.Add(recipientTraffic);
            if (sendResult.BulkSentCount > 0)
            {
                lastBulkSendingRecipient = routedRecipientIndex;
                movementRateController.ReportRecipientBulkSend(recipientId);
            }
            if (sendResult.PrioritySentCount > 0)
                lastPrioritySendingRecipient = routedRecipientIndex;
            if (!sendResult.BlockedBySharedBudget)
            {
                if (reservedRoute)
                    ClearSharedBudgetReservation();
                continue;
            }

            ReserveSharedBudget(recipientId, sendResult);
            if (sendResult.PriorityBlockedBySharedBudget)
                priorityBlockedRecipient = routedRecipientIndex;
            else
                bulkBlockedRecipient = routedRecipientIndex;
            break;
        }

        if (bulkBlockedRecipient.HasValue)
            bulkRecipientSendOffset = bulkBlockedRecipient.Value;
        else if (lastBulkSendingRecipient.HasValue)
            bulkRecipientSendOffset = (lastBulkSendingRecipient.Value + 1) % recipientIds.Count;

        if (priorityBlockedRecipient.HasValue)
            priorityRecipientSendOffset = priorityBlockedRecipient.Value;
        else if (lastPrioritySendingRecipient.HasValue)
            priorityRecipientSendOffset =
                (lastPrioritySendingRecipient.Value + 1) % recipientIds.Count;

        return traffic;
    }

    private void ReserveSharedBudget(
        string controllerId,
        MovementSendPairResult sendResult)
    {
        sharedBudgetReservedControllerId = controllerId;
        sharedBudgetReservedBytes = Math.Max(1, sendResult.RequiredSharedBudgetBytes);
        sharedBudgetReservationIsPriority = sendResult.PriorityBlockedBySharedBudget;
    }

    private void ClearSharedBudgetReservation()
    {
        sharedBudgetReservedControllerId = null;
        sharedBudgetReservedBytes = 0;
        sharedBudgetReservationIsPriority = false;
    }

    private RecipientMovementState GetOrCreateRecipientState(string controllerId)
    {
        if (recipientMovementStates.TryGetValue(
                controllerId,
                out RecipientMovementState recipient))
        {
            return recipient;
        }

        recipient = new RecipientMovementState();
        recipientMovementStates.Add(controllerId, recipient);
        return recipient;
    }

    // The due test without taking a slot. A raised cap shortens the interval, so the last slot can't trail the last due
    // poll by more than the new one; lastSlot is the last slot with that applied.
    private bool IsBulkIntervalElapsed(RecipientMovementState recipient, int receiverCapHz, out double lastSlot)
    {
        float interval = 1f / Math.Max(1, receiverCapHz);
        lastSlot = Math.Max(recipient.LastBulkSlot, recipient.LastBulkDueTime - interval + CadenceEpsilonSeconds);
        return !(recipient.HasBulkPoll && cadenceClockSeconds - lastSlot + CadenceEpsilonSeconds < interval);
    }

    // Every send's slot is at least one interval after the last and less than one before the send, so no second holds
    // more than cap + 1 sends. Each send takes the earliest such slot, so a peer reaches its cap whatever frame it started
    // on; at or above the bulk rate the slot never goes before the bulk schedule's, so the peer lines up with every poll.
    private bool IsRecipientBulkDue(
        RecipientMovementState recipient,
        int receiverCapHz,
        int bulkHz)
    {
        float interval = 1f / Math.Max(1, receiverCapHz);
        // Whole bulk intervals after the last bulk slot, never after this poll.
        double bulkSlot = cadenceClockSeconds - bulkPollElapsed;
        double earliestSlot = cadenceClockSeconds - interval + CadenceEpsilonSeconds;
        if (!recipient.HasBulkPoll)
        {
            recipient.HasBulkPoll = true;
            recipient.LastBulkSlot = receiverCapHz >= bulkHz
                ? Math.Max(bulkSlot, earliestSlot)
                : cadenceClockSeconds;
            recipient.LastBulkDueTime = cadenceClockSeconds;
            return true;
        }

        bool elapsed = IsBulkIntervalElapsed(recipient, receiverCapHz, out double lastSlot);
        // Kept when not due too, so a cap that rises and drops back before the next send still holds that send back.
        recipient.LastBulkSlot = lastSlot;
        if (!elapsed) return false;

        double slot = Math.Max(lastSlot + interval, earliestSlot);
        recipient.LastBulkSlot = receiverCapHz >= bulkHz ? Math.Max(slot, bulkSlot) : slot;
        recipient.LastBulkDueTime = cadenceClockSeconds;
        return true;
    }

    private MovementTrafficFrame SendMovementToRecipient(
        string controllerId,
        RecipientMovementState recipient,
        List<CapturedMovement> capturedMovements,
        bool includeAuthoritativeAgents,
        bool includePriorityAgent,
        out MovementSendPairResult sendResult)
    {
        ReusableMovementBatches<AgentData> movement = recipient.Movement;
        ReusableMovementBatches<AgentData> priorityMovement =
            recipient.PriorityMovement;
        ReusableMovementBatches<AgentMountData> mountMovement =
            recipient.MountMovement;
        movement.Clear();
        priorityMovement.Clear();
        mountMovement.Clear();

        Agent recipientFocus = null;
        float focusSpeed = 0f;
        if (movementRateController.TryGetReceiverFocusAgentId(
                controllerId,
                out Guid focusAgentId) &&
            agentRegistry.TryGetAgentInfo(focusAgentId, out CoopAgentInfo focusInfo) &&
            focusInfo.Agent != null &&
            focusInfo.Agent.Mission != null &&
            focusInfo.Agent.IsActive())
        {
            recipientFocus = focusInfo.Agent;
            focusSpeed = recipientFocus.GetRealGlobalVelocity().AsVec2.Length;
        }

        if (captureKeys.Length < capturedMovements.Count)
            captureKeys = new MovementPriorityKey[capturedMovements.Count];
        prioritizedCaptures.Clear();
        for (int index = 0; index < capturedMovements.Count; index++)
        {
            CapturedMovement captured = capturedMovements[index];
            if ((captured.IsPriority && !includePriorityAgent) ||
                (!captured.IsPriority && !includeAuthoritativeAgents))
            {
                continue;
            }

            Guid agentId = captured.AgentInfo.AgentId;
            if (WithholdSeatedMovement(controllerId, recipient, captured)) continue;
            recipient.LastSentMovement.TryGetValue(agentId, out LastSentMovementState lastState);
            bool shouldSend = captured.IsMount
                ? ShouldSendMovement(lastState, captured.MountData)
                : ShouldSendMovement(lastState, captured.AgentData);
            if (!shouldSend) continue;

            float? distance = recipientFocus == null
                ? (float?)null
                : captured.AgentInfo.Agent.Position.Distance(recipientFocus.Position);
            if (CanHoldForDistance(lastState, captured))
            {
                lastState.DistanceBand = distanceBands.Classify(distance, captured.Speed, focusSpeed, lastState.DistanceBand);
                float secondsSinceLastSend = totalSimulationTime - lastState.LastSentTime;
                if (distanceBands.IsHeld(lastState.DistanceBand, captured.CarriesHorse, secondsSinceLastSend)) continue;
            }

            MarkMovementPending(recipient, agentId);
            recipient.MovementPendingSince.TryGetValue(agentId, out float pendingSince);
            float? lastSuccessfulSendTime = lastState?.LastSentTime;
            captureKeys[index] = movementPriorityScheduler.CreateKey(
                captured.IsPriority,
                distance,
                totalSimulationTime,
                lastSuccessfulSendTime,
                pendingSince,
                agentId);
            prioritizedCaptures.Add(index);
        }

        // Keys break ties by agent id, so sorting indexes gives the same order as sorting the snapshots did.
        prioritizedCaptures.Sort(compareCaptureKeys);
        foreach (int index in prioritizedCaptures)
        {
            CapturedMovement captured = capturedMovements[index];
            MovementPriorityKey priority = captureKeys[index];
            if (captured.IsMount)
            {
                mountMovement
                    .GetOrCreate(captured.AgentInfo)
                    .Add(
                        captured.AgentInfo,
                        captured.MountData,
                        priority);
            }
            else if (captured.IsPriority)
            {
                priorityMovement
                    .GetOrCreate(captured.AgentInfo)
                    .Add(
                        captured.AgentInfo,
                        captured.AgentData,
                        priority);
            }
            else
            {
                movement
                    .GetOrCreate(captured.AgentInfo)
                    .Add(
                        captured.AgentInfo,
                        captured.AgentData,
                        priority);
            }
        }

        int maxPayloadBytes = client.GetMaxUnreliablePayloadBytes(controllerId);
        movementBatchSender.ConfigureRecipient(
            controllerId,
            movementRateController.GetReceiverIncomingBytesPerSecond(controllerId),
            maxPayloadBytes);
        // Schedule the main player, ordinary agents and mounts together so lower tiers cannot spend
        // tokens while a higher-priority packet is waiting for the shared bucket to refill.
        sendResult = movementBatchSender.SendInterleaved(
            controllerId,
            EnumerateAgentMovementBatches(priorityMovement, movement),
            firstLegacyBatch: null,
            CreateMovementPacket,
            (agentId, data) =>
            {
                RecordSentMovement(recipient, agentId, data);
                // Skips the AI registry lookup until an inspect starts recording.
                if (!DeckMovementProbe.IsRecording) return;
                bool ai = data.DeckShip != Guid.Empty && agentRegistry.TryGetAgentInfo(agentId, out var info)
                    && info.Agent.Controller == AgentControllerType.AI;
                DeckMovementProbe.Record(controllerId, agentId, data, ai, totalSimulationTime);
            },
            mountMovement.Compact.Values,
            mountMovement.Legacy,
            CreateMountMovementPacket,
            (agentId, data) => RecordSentMovement(recipient, agentId, data),
            maxPayloadBytes);

        return movementBatchSender.EndFrame(
            controllerId,
            sendResult.First.DeferredCount + sendResult.Second.DeferredCount,
            GetMaximumDeferredAge(recipient));
    }

    private static IEnumerable<MovementBatch<AgentData>> EnumerateAgentMovementBatches(
        ReusableMovementBatches<AgentData> priorityMovement,
        ReusableMovementBatches<AgentData> movement)
    {
        foreach (MovementBatch<AgentData> batch in priorityMovement.Compact.Values)
            yield return batch;
        if (priorityMovement.Legacy != null)
            yield return priorityMovement.Legacy;
        foreach (MovementBatch<AgentData> batch in movement.Compact.Values)
            yield return batch;
        if (movement.Legacy != null)
            yield return movement.Legacy;
    }

    private static int CountActiveMissionAgents()
    {
        int count = 0;
        foreach (Agent agent in Mission.Current.Agents)
        {
            if (agent != null && agent.IsActive()) count++;
        }
        return count;
    }

    private static double ElapsedMilliseconds(long startedAt) =>
        (Stopwatch.GetTimestamp() - startedAt) * 1000d / Stopwatch.Frequency;

    private bool ShouldSendMovement(
        LastSentMovementState lastState,
        AgentData current)
    {
        if (lastState == null)
            return true;

        if (lastState.IsMount ||
            HasMovementChanged(lastState.AgentData, current) ||
            IsHeartbeatDue(lastState))
            return true;

        return false;
    }

    private bool ShouldSendMovement(
        LastSentMovementState lastState,
        AgentMountData current)
    {
        if (lastState == null)
            return true;

        if (!lastState.IsMount ||
            HasMountMovementChanged(lastState.MountData, current) ||
            IsHeartbeatDue(lastState))
            return true;

        return false;
    }

    private void RecordSentMovement(
        RecipientMovementState recipient,
        Guid agentId,
        AgentData current)
    {
        if (!recipient.LastSentMovement.TryGetValue(
                agentId,
                out LastSentMovementState sentState))
        {
            sentState = new LastSentMovementState();
            recipient.LastSentMovement.Add(agentId, sentState);
        }
        sentState.AgentData = current;
        sentState.MountData = null;
        sentState.IsMount = false;
        sentState.LastSentTime = totalSimulationTime;
        recipient.MovementPendingSince.Remove(agentId);
    }

    private void RecordSentMovement(
        RecipientMovementState recipient,
        Guid agentId,
        AgentMountData current)
    {
        if (!recipient.LastSentMovement.TryGetValue(
                agentId,
                out LastSentMovementState sentState))
        {
            sentState = new LastSentMovementState();
            recipient.LastSentMovement.Add(agentId, sentState);
        }
        sentState.AgentData = default;
        sentState.MountData = current;
        sentState.IsMount = true;
        sentState.LastSentTime = totalSimulationTime;
        recipient.MovementPendingSince.Remove(agentId);
    }

    private void MarkMovementPending(
        RecipientMovementState recipient,
        Guid agentId)
    {
        if (!recipient.MovementPendingSince.ContainsKey(agentId))
            recipient.MovementPendingSince[agentId] = totalSimulationTime;
    }

    private float GetMaximumDeferredAge(RecipientMovementState recipient)
    {
        float maximumAge = 0f;
        foreach (float pendingSince in recipient.MovementPendingSince.Values)
            maximumAge = Math.Max(maximumAge, totalSimulationTime - pendingSince);
        return maximumAge;
    }

    // Whether this change may wait for its distance band. A held change still differs from the last sent state, so it
    // goes out on a later tick; the priority agent, first sends, mount/dismount changes and deck poses never wait.
    private bool CanHoldForDistance(LastSentMovementState last, in CapturedMovement captured)
    {
#if DEBUG
        if (!distanceBandsEnabled) return false;
#endif
        if (captured.IsPriority) return false;
        if (!captured.IsMount && captured.AgentData.HasDeckPose) return false;
        if (last == null || last.IsMount != captured.IsMount) return false;
        if (captured.IsMount) return true;
        bool wasMounted = last.AgentData.MountData != null;
        bool isMounted = captured.AgentData.MountData != null;
        return wasMounted == isMounted;
    }

    private bool IsHeartbeatDue(LastSentMovementState state)
    {
        return totalSimulationTime - state.LastSentTime >= ForcedSyncIntervalSeconds;
    }

    private static bool HasMovementChanged(AgentData previous, AgentData current)
    {
        return HasPoseMoved(previous, current) ||
               (current.MovementDirection - previous.MovementDirection).LengthSquared > DirectionDeltaThresholdSq ||
               (current.InputVector - previous.InputVector).LengthSquared > DirectionDeltaThresholdSq ||
               (current.LookDirection - previous.LookDirection).LengthSquared > DirectionDeltaThresholdSq ||
               Math.Abs(current.Speed - previous.Speed) > SpeedDeltaThreshold ||
               HasMountMovementChanged(previous.MountData, current.MountData);
    }

    private static bool HasMountMovementChanged(AgentMountData previous, AgentMountData current)
    {
        if (previous == null || current == null)
            return previous != current;

        return (current.MountPosition - previous.MountPosition).LengthSquared > PositionDeltaThresholdSq ||
               (current.MountMovementDirection - previous.MountMovementDirection).LengthSquared > DirectionDeltaThresholdSq ||
               (current.MountInputVector - previous.MountInputVector).LengthSquared > DirectionDeltaThresholdSq ||
               (current.MountLookDirection - previous.MountLookDirection).LengthSquared > DirectionDeltaThresholdSq ||
               Math.Abs(current.MountSpeed - previous.MountSpeed) > SpeedDeltaThreshold ||
               current.MountAction0Index != previous.MountAction0Index ||
               current.MountAction0Flag != previous.MountAction0Flag ||
               current.MountAction0TurnDirection != previous.MountAction0TurnDirection ||
               current.MountAction0TurnActionIndex != previous.MountAction0TurnActionIndex ||
               current.MountAction0IsSyntheticTurn != previous.MountAction0IsSyntheticTurn ||
               (current.MountAction0IsSyntheticTurn &&
                   Math.Abs(current.MountAction0Progress - previous.MountAction0Progress) >
                       AnimationProgressDeltaThreshold) ||
               current.MountAction1Index != previous.MountAction1Index ||
               current.MountAction1Flag != previous.MountAction1Flag ||
               current.MountMovementId != previous.MountMovementId ||
               current.MountAgentId != previous.MountAgentId ||
               !string.Equals(
                   current.MountIdentityScopeId,
                   previous.MountIdentityScopeId,
                   StringComparison.Ordinal);
    }

    private void RemoveStaleLocalState()
    {
        foreach (RecipientMovementState recipient in recipientMovementStates.Values)
        {
            staleAgentIds.Clear();
            foreach (Guid agentId in recipient.LastSentMovement.Keys)
            {
                if (!broadcastAgentIds.Contains(agentId))
                    staleAgentIds.Add(agentId);
            }
            foreach (Guid agentId in recipient.MovementPendingSince.Keys)
            {
                if (!broadcastAgentIds.Contains(agentId))
                    staleAgentIds.Add(agentId);
            }

            foreach (Guid agentId in staleAgentIds)
            {
                recipient.LastSentMovement.Remove(agentId);
                recipient.MovementPendingSince.Remove(agentId);
            }
        }
    }

    public void ReplaySyntheticMountTurnAnimationsAfterNativeTick()
    {
        _completedSyntheticMountTurns.Clear();
        foreach (var pair in _syntheticMountTurns)
        {
            Agent mount = pair.Key;
            SyntheticMountTurnState syntheticTurn = pair.Value;
            bool stillLocallyControlled =
                syntheticTurn.Rider == null
                    ? mount != null
                        && mount.RiderAgent == null
                        && agentRegistry.IsLocallyControlled(mount)
                    : mount != null
                        && ReferenceEquals(
                            mount.RiderAgent,
                            syntheticTurn.Rider)
                        && agentRegistry.IsLocallyControlled(
                            syntheticTurn.Rider);
            if (mount == null
                || mount.Mission == null
                || !mount.IsActive()
                || !stillLocallyControlled)
            {
                _completedSyntheticMountTurns.Add(mount);
                continue;
            }

            visualActionAccessor.TrySetAction(
                mount,
                0,
                new ActionIndexCache(syntheticTurn.ActionIndex),
                syntheticTurn.Progress,
                UseActionBlendPeriod);
        }
        foreach (Agent mount in _completedSyntheticMountTurns)
            ClearSyntheticMountTurn(mount);

        _completedRemoteSyntheticMountTurns.Clear();
        foreach (var pair in _remoteSyntheticMountTurns)
        {
            Agent mount = pair.Key;
            RemoteSyntheticMountTurnState syntheticTurn = pair.Value;
            if (mount == null
                || mount.Mission == null
                || !mount.IsActive())
            {
                _completedRemoteSyntheticMountTurns.Add(mount);
                continue;
            }

            Agent rider = mount.RiderAgent;
            if (agentRegistry.IsLocallyControlled(mount)
                || (rider != null
                    && agentRegistry.IsLocallyControlled(rider)))
            {
                _completedRemoteSyntheticMountTurns.Add(mount);
                continue;
            }

            visualActionAccessor.TrySetAction(
                mount,
                0,
                new ActionIndexCache(syntheticTurn.ActionIndex),
                syntheticTurn.Progress,
                UseActionBlendPeriod);
            syntheticTurn.FramesSinceUpdate++;
            if (syntheticTurn.ClearRequested
                && syntheticTurn.FramesSinceUpdate
                    >= RemoteSyntheticMountTurnClearGraceFrames)
            {
                _completedRemoteSyntheticMountTurns.Add(mount);
            }
        }

        foreach (Agent mount in _completedRemoteSyntheticMountTurns)
            _remoteSyntheticMountTurns.Remove(mount);
    }

    private void UpdateRemoteSyntheticMountTurn(
        Agent mount,
        AgentMountData mountData)
    {
        if (mount == null) return;

        bool syntheticTurn =
            mountData != null
            && mountData.MountAction0IsSyntheticTurn
            && mountData.MountSpeed <= AgentMountData.StationarySpeedThreshold
            && mountData.MountAction0TurnDirection != AgentMountData.NoTurn
            && mountData.MountAction0TurnActionIndex
                != AgentMountData.NoActionIndex;
        if (!syntheticTurn)
        {
            if (_remoteSyntheticMountTurns.TryGetValue(
                    mount,
                    out RemoteSyntheticMountTurnState completedTurn))
            {
                completedTurn.ClearRequested = true;
            }
            return;
        }

        if (!_remoteSyntheticMountTurns.TryGetValue(
                mount,
                out RemoteSyntheticMountTurnState activeTurn)
            || activeTurn.Direction
                != mountData.MountAction0TurnDirection
            || activeTurn.ActionIndex
                != mountData.MountAction0TurnActionIndex)
        {
            if (!AgentActionData.TryResolveActionIndex(
                    mountData.MountAction0TurnActionIndex,
                    out ActionIndexCache turnAction))
            {
                if (activeTurn != null)
                    activeTurn.ClearRequested = true;
                return;
            }

            _remoteSyntheticMountTurns[mount] =
                new RemoteSyntheticMountTurnState(
                    mountData.MountAction0TurnDirection,
                    turnAction.Index,
                    mountData.MountAction0Progress);
            return;
        }

        if (activeTurn.ClearRequested)
            activeTurn.Progress = mountData.MountAction0Progress;
        else if (mountData.MountAction0Progress > activeTurn.Progress)
            activeTurn.Progress = mountData.MountAction0Progress;
        activeTurn.FramesSinceUpdate = 0;
        activeTurn.ClearRequested = false;
    }

    private int EnsureStationaryMountTurnAnimation(
        Agent mount,
        float elapsedSeconds,
        out int turnActionIndex,
        out float turnProgress,
        out bool syntheticTurn)
    {
        turnActionIndex = AgentMountData.NoActionIndex;
        turnProgress = 0f;
        syntheticTurn = false;
        if (mount == null || !mount.IsActive()) return AgentMountData.NoTurn;

        Vec2 currentDirection = mount.GetMovementDirection();
        bool hasPreviousDirection = _lastMountDirections.TryGetValue(
            mount,
            out Vec2 previousDirection);
        if (_syntheticMountTurns.TryGetValue(
                mount,
                out SyntheticMountTurnState pendingTurn)
            && HasMovementIntent(mount, pendingTurn.Rider))
        {
            ClearSyntheticMountTurn(mount);
            _lastMountDirections[mount] = currentDirection;
            return AgentMountData.NoTurn;
        }
        ActionIndexCache currentAction = mount.GetCurrentAction(0);
        if (mount.GetRealGlobalVelocity().AsVec2.Length > AgentMountData.StationarySpeedThreshold)
        {
            ClearSyntheticMountTurn(mount);
            bool drivenLocomotion =
                mount.MovementInputVector.LengthSquared > 0.0001f
                || AgentMountData.IsLocomotionAction(
                    currentAction.Index,
                    null);
            if (!hasPreviousDirection || drivenLocomotion)
            {
                // Retain the final moving facing for the first stationary snapshot.
                _lastMountDirections[mount] = currentDirection;
            }
            return AgentMountData.NoTurn;
        }

        int activeTurnDirection = AgentMountData.GetStationaryTurnDirection(
            currentAction.Index);
        if (_syntheticMountTurns.TryGetValue(
                mount,
                out SyntheticMountTurnState activeSyntheticTurn))
        {
            if (activeTurnDirection != AgentMountData.NoTurn
                && currentAction.Index != activeSyntheticTurn.ActionIndex)
            {
                ClearSyntheticMountTurn(mount);
                _lastMountDirections[mount] = currentDirection;
                turnActionIndex = currentAction.Index;
                turnProgress = mount.GetCurrentActionProgress(0);
                return activeTurnDirection;
            }

            if (!ReferenceEquals(
                    activeSyntheticTurn.Rider,
                    mount.RiderAgent))
            {
                int direction = activeSyntheticTurn.Direction;
                int actionIndex = activeSyntheticTurn.ActionIndex;
                ClearSyntheticMountTurn(mount);
                StartSyntheticMountTurn(
                    mount,
                    direction,
                    actionIndex);
                activeSyntheticTurn = _syntheticMountTurns[mount];
            }

            activeSyntheticTurn.ElapsedSeconds += Math.Max(0f, elapsedSeconds);
            if (activeSyntheticTurn.ElapsedSeconds + 0.0001f
                >= SyntheticMountTurnDurationSeconds)
            {
                ClearSyntheticMountTurn(mount);
                _lastMountDirections[mount] = currentDirection;
                return AgentMountData.NoTurn;
            }

            turnActionIndex = activeSyntheticTurn.ActionIndex;
            turnProgress = activeSyntheticTurn.Progress;
            syntheticTurn = true;
            return activeSyntheticTurn.Direction;
        }

        if (activeTurnDirection != AgentMountData.NoTurn)
        {
            _lastMountDirections[mount] = currentDirection;
            turnActionIndex = currentAction.Index;
            turnProgress = mount.GetCurrentActionProgress(0);
            return activeTurnDirection;
        }

        if (!hasPreviousDirection)
        {
            _lastMountDirections[mount] = currentDirection;
            return AgentMountData.NoTurn;
        }

        int turnDirection = AgentMountData.GetTurnDirection(previousDirection, currentDirection);
        if (turnDirection == AgentMountData.NoTurn)
            return AgentMountData.NoTurn;

        string desiredActionName = AgentMountData.GetStationaryTurnActionName(
            null,
            mount.Monster?.MonsterUsage,
            turnDirection);
        ActionIndexCache desiredAction = ActionIndexCache.Create(desiredActionName);
        turnActionIndex = desiredAction.Index;
        StartSyntheticMountTurn(
            mount,
            turnDirection,
            desiredAction.Index);
        _lastMountDirections[mount] = currentDirection;
        syntheticTurn = true;
        return turnDirection;
    }

    private void StartSyntheticMountTurn(
        Agent mount,
        int turnDirection,
        int actionIndex)
    {
        Agent rider = mount.RiderAgent;
        AgentControllerType originalController = mount.Controller;
        if (originalController != AgentControllerType.None)
            mount.Controller = AgentControllerType.None;
        puppetMountStateRepairer.PreserveRiderlessPuppet(mount);
        _syntheticMountTurns[mount] =
            new SyntheticMountTurnState(
                turnDirection,
                rider,
                actionIndex,
                originalController);
    }

    private static bool HasMovementIntent(Agent mount, Agent rider)
    {
        return mount.MovementInputVector.LengthSquared > 0.0001f
            || (rider != null
                && rider.IsActive()
                && rider.MovementInputVector.LengthSquared > 0.0001f);
    }

    private void ClearSyntheticMountTurn(Agent mount)
    {
        if (!_syntheticMountTurns.TryGetValue(
                mount,
                out SyntheticMountTurnState syntheticTurn))
            return;

        _syntheticMountTurns.Remove(mount);
        if (mount != null
            && mount.IsActive()
            && mount.Controller == AgentControllerType.None
            && syntheticTurn.OriginalController != AgentControllerType.None
            && (syntheticTurn.Rider == null
                ? agentRegistry.IsLocallyControlled(mount)
                : ReferenceEquals(mount.RiderAgent, syntheticTurn.Rider)
                    && agentRegistry.IsLocallyControlled(syntheticTurn.Rider)))
        {
            puppetMountStateRepairer.PrepareForAiControl(mount);
            mount.Controller = syntheticTurn.OriginalController;
        }
        puppetMountStateRepairer.PreserveRiderlessPuppet(mount);
    }

    private static void AddToBatch<T>(
        Dictionary<string, MovementBatch<T>> compactBatches,
        ref MovementBatch<T> legacyBatch,
        CoopAgentInfo agentInfo,
        T data,
        bool isPriority = false)
    {
        MovementBatch<T> batch;
        if (agentInfo.MovementId == 0)
        {
            batch = legacyBatch ??= new MovementBatch<T>(null, isPriority);
        }
        else if (!compactBatches.TryGetValue(agentInfo.MovementScopeId, out batch))
        {
            batch = new MovementBatch<T>(agentInfo.MovementScopeId, isPriority);
            compactBatches[agentInfo.MovementScopeId] = batch;
        }

        batch.Add(agentInfo, data);
    }

    private static void AddToBatch<T>(
        Dictionary<string, MovementBatch<T>> compactBatches,
        ref MovementBatch<T> legacyBatch,
        CoopAgentInfo agentInfo,
        T data,
        MovementPriorityKey priority,
        bool isPriority = false)
    {
        MovementBatch<T> batch;
        if (agentInfo.MovementId == 0)
        {
            batch = legacyBatch ??= new MovementBatch<T>(null, isPriority);
        }
        else if (!compactBatches.TryGetValue(agentInfo.MovementScopeId, out batch))
        {
            batch = new MovementBatch<T>(agentInfo.MovementScopeId, isPriority);
            compactBatches[agentInfo.MovementScopeId] = batch;
        }

        batch.Add(agentInfo, data, priority);
    }

    // Stamp every candidate fragment with the current capture sequence.
    private IPacket CreateMovementPacket(
        string identityScopeId,
        ushort[] compactIds,
        Guid[] canonicalIds,
        AgentData[] data)
    {
        Guid[] deckShips = IndexDecks(data);
        return identityScopeId == null
            ? new MovementPacket(canonicalIds, data, controllerIdProvider.ControllerId, sampleSequence: sampleSequence, deckShips: deckShips)
            : new MovementPacket(identityScopeId, compactIds, data, controllerIdProvider.ControllerId, sampleSequence: sampleSequence, deckShips: deckShips);
    }

    // Standalone mounts share the rider capture clock but retain per-agent receive ordering.
    private IPacket CreateMountMovementPacket(
        string identityScopeId,
        ushort[] compactIds,
        Guid[] canonicalIds,
        AgentMountData[] data)
    {
        return identityScopeId == null
            ? new MountMovementPacket(canonicalIds, data, controllerIdProvider.ControllerId, sampleSequence: sampleSequence)
            : new MountMovementPacket(identityScopeId, compactIds, data, controllerIdProvider.ControllerId, sampleSequence: sampleSequence);
    }

    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        var movement = (MovementPacket)packet;
        int idCount = movement.AgentIds?.Length ?? movement.AgentGuids?.Length ?? 0;
        if (idCount == 0 || movement.Agents == null ||
            movement.Agents.Length != idCount ||
            (movement.AuthorityRevisions != null && movement.AuthorityRevisions.Length != idCount))
        {
            return;
        }

        if (_disposed) return;

        bool usesCompactIds = movement.AgentIds != null;
        var snapshots = new ReceivedMovement[idCount];
        for (int i = 0; i < idCount; i++)
        {
            AgentData data = movement.Agents[i];
            data.ResolveDeckShip(movement.DeckShips);
            snapshots[i] = new ReceivedMovement(
                movement.IdentityScopeId,
                usesCompactIds ? movement.AgentIds[i] : (ushort)0,
                usesCompactIds ? Guid.Empty : movement.AgentGuids[i],
                usesCompactIds,
                data,
                movement.AuthorityRevisions?[i] ?? 0,
                movement.SampleSequence);
        }

        QueueReceivedMovement(peer, movement.SenderControllerId, snapshots);
    }

    private void QueueMountMovement(NetPeer peer, MountMovementPacket movement)
    {
        int idCount = movement.MountIds?.Length ?? movement.MountGuids?.Length ?? 0;
        if (idCount == 0 || movement.Mounts == null || movement.Mounts.Length != idCount || _disposed ||
            (movement.AuthorityRevisions != null && movement.AuthorityRevisions.Length != idCount))
            return;

        bool usesCompactIds = movement.MountIds != null;
        var snapshots = new ReceivedMovement[idCount];
        for (int i = 0; i < idCount; i++)
        {
            snapshots[i] = new ReceivedMovement(
                movement.IdentityScopeId,
                usesCompactIds ? movement.MountIds[i] : (ushort)0,
                usesCompactIds ? Guid.Empty : movement.MountGuids[i],
                usesCompactIds,
                movement.Mounts[i],
                movement.AuthorityRevisions?[i] ?? 0,
                movement.SampleSequence);
        }

        QueueReceivedMovement(peer, movement.SenderControllerId, snapshots);
    }

    private void QueueReceivedMovement(
        NetPeer peer, string packetSenderId, ReceivedMovement[] snapshots)
    {
        if (!TryCaptureSender(peer, packetSenderId, out string senderId, out bool directPeer))
            return;

        long queuedAt = Stopwatch.GetTimestamp();
        // Resolve and apply each received packet in one game-thread action so it remains FIFO-ordered
        // with spawn, deployment, and authority work queued by earlier messages.
        GameThread.RunSafe(
            () =>
            {
                double queueMilliseconds = ElapsedMilliseconds(queuedAt);
                long applyStartedAt = Stopwatch.GetTimestamp();
                try
                {
                    ApplyMovement(peer, senderId, directPeer, snapshots);
                }
                finally
                {
                    movementRateController.ReportReceive(
                        queueMilliseconds,
                        ElapsedMilliseconds(applyStartedAt),
                        snapshots.Length);
                }
            },
            context: nameof(HandlePacket));
    }

    private bool TryCaptureSender(
        NetPeer peer, string packetSenderId, out string senderId, out bool directPeer)
    {
        senderId = null;
        directPeer = false;
        if (peer == null) return false;

        foreach (string controllerId in missionContext.ControllersInMission)
        {
            if (!missionContext.TryGetPeer(controllerId, out NetPeer mappedPeer) ||
                !ReferenceEquals(mappedPeer, peer))
                continue;

            if (!string.IsNullOrEmpty(packetSenderId) && packetSenderId != controllerId)
                return false;

            senderId = controllerId;
            directPeer = true;
            return true;
        }

        // The campaign relay forwards the inner packet, so its sender must travel in that packet.
        if (string.IsNullOrEmpty(packetSenderId) || !IsRelayPeer(peer))
            return false;

        senderId = packetSenderId;
        return IsMissionMember(senderId);
    }

    private bool IsRelayPeer(NetPeer peer)
    {
        var endpoint = relayNetwork?.ServerEndpoint;
        return endpoint != null && endpoint.Port == peer.Port &&
               endpoint.Address.Equals(peer.Address);
    }

    private bool IsMissionMember(string controllerId)
    {
        foreach (string member in missionContext.ControllersInMission)
        {
            if (member == controllerId)
                return true;
        }
        return false;
    }

    // Validate authority and sample order on the game thread before changing any puppet state.
    private void ApplyMovement(
        NetPeer peer, string senderId, bool directPeer,
        IReadOnlyList<ReceivedMovement> snapshots)
    {
        if (_disposed || Mission.Current == null || !IsMissionMember(senderId)) return;

        // A removed direct mapping must not become an anonymous relay while this apply is queued.
        if (directPeer
            ? !missionContext.TryGetPeer(senderId, out NetPeer mappedPeer) || !ReferenceEquals(mappedPeer, peer)
            : !IsRelayPeer(peer))
            return;

        using (new AllowedThread())
        {
            foreach (ReceivedMovement snapshot in snapshots)
            {
                CoopAgentInfo agentInfo;
                bool found = snapshot.UsesCompactId
                    ? agentRegistry.TryGetAgentInfo(
                        snapshot.IdentityScopeId, snapshot.CompactId, out agentInfo)
                    : agentRegistry.TryGetAgentInfo(snapshot.CanonicalId, out agentInfo);
                if (!found || agentInfo.CurrentAuthority != senderId ||
                    agentInfo.AuthorityRevision != snapshot.AuthorityRevision) continue;

                Agent agent = agentInfo.Agent;
                AgentData data = snapshot.Data;

                // The agent may have become invalid (player left, mission torn down) between queueing
                // and running; only apply while it is still active in the current mission.
                if (agent == null || agent.Mission != Mission.Current || agent.IsActive() == false)
                    continue;

                // Locally adopted agents must not consume their former remote movement stream.
                if (agentRegistry.IsLocallyControlled(agent))
                    continue;

                if (!IsNewMovementSequence(agentInfo, snapshot.SampleSequence))
                    continue;

                if (snapshot.IsMount)
                {
                    RecordMovementSequence(agentInfo, snapshot.SampleSequence);
                    _mountMovementApplier.ApplySnapshot(
                        snapshot.IdentityScopeId,
                        snapshot.CompactId,
                        snapshot.CanonicalId,
                        snapshot.UsesCompactId,
                        snapshot.MountData);
                    continue;
                }

                // The owner's applied seat owns the puppet's pose until its release applies here, so a sample in between, sent
                // before the seat or racing the release on this unordered channel, is dropped.
                if (stationSeats?.IsAppliedSeat(agentInfo.AgentId) == true)
                {
                    RecordMovementSequence(agentInfo, snapshot.SampleSequence);
                    seatedIgnored++;
                    continue;
                }

                // The interpolator owns a deck pose and its rebased directions every tick.
                if (data.HasDeckPose)
                {
                    RecordMovementSequence(agentInfo, snapshot.SampleSequence);
                    ApplyDeckMovement(agentInfo.AgentId, agent, data);
                    continue;
                }

                string riderScope = snapshot.IdentityScopeId ?? agentInfo.MovementScopeId;
                bool applyMount = TryAcceptEmbeddedMountSequence(
                    agent, riderScope, data.MountData, senderId, snapshot.SampleSequence);
                // A mounted target couples both poses; do not replace or refresh it with an older horse pose.
                if (!applyMount && agent.HasMount) continue;
                RecordMovementSequence(agentInfo, snapshot.SampleSequence);

                Agent previousMount = agent.MountAgent;
                if (applyMount)
                    SyncMountState(agent, riderScope, data);
                if (!ReferenceEquals(previousMount, agent.MountAgent))
                {
                    if (previousMount != null)
                        UpdateRemoteSyntheticMountTurn(previousMount, null);
                    if (agent.MountAgent != null)
                        _interpolator.Forget(agent.MountAgent);
                }

                // A puppet horse must not run local AI between owner snapshots and fight their heading/input.
                if (agent.MountAgent is Agent puppetMount && puppetMount.Controller != AgentControllerType.None)
                {
                    puppetMount.Controller = AgentControllerType.None;
                    puppetMountStateRepairer.PreserveRiderlessPuppet(puppetMount);
                }

                // A point-owned settlement puppet (seated, at an animation point) gets NO
                // continuous-state writes: the local point it uses drives alignment and animation
                // natively, and every direction/look write here would fight it (the seated-NPC
                // spin). Its position target still flows to the interpolator below.
                if (!LocationPoseLock.IsPointOwned(locationAuthorityState, agent))
                {
                    if (!agent.HasMount)
                        data.ApplyContinuousState(agent);
                    if (data.MountData != null && agent.MountAgent is Agent remoteMount)
                    {
                        data.MountData.ApplyAnimationState(remoteMount);
                        UpdateRemoteSyntheticMountTurn(remoteMount, data.MountData);
                    }
                }

                // Position is reconciled per-frame by the interpolator (smoother than a per-packet
                // correction bound to the ~10ms poll cadence); push the latest targets it eases toward.
                if (agent.HasMount && data.MountData != null)
                {
                    _interpolator.SetMountedRiderTarget(agent, data);
                }
                else
                {
                    _interpolator.SetRiderTarget(agent, data);
                }
            }
        }
    }

    // Keep ordering per registration and authority generation, not per packet batch or transport connection.
    private bool IsNewMovementSequence(CoopAgentInfo agentInfo, long sequence)
    {
        return !receivedMovementSequences.TryGetValue(agentInfo.AgentId, out var previous) ||
            !ReferenceEquals(previous.Registration, agentInfo) ||
            previous.Authority != agentInfo.CurrentAuthority ||
            previous.Revision != agentInfo.AuthorityRevision ||
            sequence > previous.Sequence;
    }

    // Record only after deciding which snapshot state can be applied.
    private void RecordMovementSequence(CoopAgentInfo agentInfo, long sequence)
    {
        receivedMovementSequences[agentInfo.AgentId] =
            (agentInfo, agentInfo.CurrentAuthority, agentInfo.AuthorityRevision, sequence);
    }

    // Rider and loose-horse streams share a clock only when the embedded horse generation also matches.
    private bool TryAcceptEmbeddedMountSequence(
        Agent rider, string riderScope, AgentMountData data, string senderId, long sequence)
    {
        if (data?.MountAuthorityRevision == null) return true;
        Agent horse = ResolveRegisteredHorse(rider, riderScope, data);
        if (horse == null || horse.Mission != Mission.Current || !horse.IsActive() ||
            (horse.RiderAgent != null && horse.RiderAgent != rider) ||
            !agentRegistry.TryGetAgentInfo(horse, out var info) ||
            info.CurrentAuthority != senderId || info.AuthorityRevision != data.MountAuthorityRevision)
            return true;

        if (!IsNewMovementSequence(info, sequence)) return false;
        RecordMovementSequence(info, sequence);
        return true;
    }

    // [Game thread] Replicate the owner's mount/dismount onto its puppet. The per-tick AgentData reports
    // whether the owner is mounted (MountData != null) and WHICH horse (MountId, when it's registered);
    // without acting on the transition a puppet stays stuck on its horse after the owner dismounts (and
    // never re-mounts). MountAgent is set directly (controller-independent — puppets have no controller to
    // process a mount/dismount input flag); the movement sync then keeps the rider/horse positioned.
    // AgentData.Apply still syncs the mount's pose while both are mounted.
    private void SyncMountState(
        Agent agent,
        string riderIdentityScopeId,
        AgentData data)
    {
        bool ownerMounted = data.MountData != null;

        if (!ownerMounted && agent.HasMount)
        {
            // Owner dismounted: get the puppet off the horse. Remember the horse for a possible re-mount, and
            // stop interpolating it (its target is no longer being reported).
            Agent horse = agent.MountAgent;
            resolvedMountIdentities.Remove(agent);
            _dismountedHorses[agent] = horse;
            _interpolator.Forget(horse);
            agent.MountAgent = null;
            LogMountLink("dismount", agent, horse, "none");
            RestoreLocallyControlledMount(horse);
        }
        else if (ownerMounted && !agent.HasMount)
        {
            // Owner (re)mounted: prefer the exact horse it reports (registered mounts carry their id); fall
            // back to the one the puppet last left for unregistered horses.
            Agent horse = ResolveRegisteredHorse(
                agent,
                riderIdentityScopeId,
                data.MountData);
            string horseSource = horse != null ? "registered" : "none";
            if (horse == null && _dismountedHorses.TryGetValue(agent, out horse) && horse != null)
                horseSource = "dismounted";
            if (horse != null && horse.IsActive() && horse.RiderAgent == null)
            {
                agent.MountAgent = horse;
                LogMountLink("remount", agent, horse, horseSource);
            }
            _dismountedHorses.Remove(agent);
            if (!agent.HasMount)
                resolvedMountIdentities.Remove(agent);
        }
        else if (ownerMounted && agent.HasMount)
        {
            // Owner switched horses (dismount + different re-mount inside one poll interval): the reported
            // mount id no longer matches the horse the puppet sits on — move it over so damage routed by the
            // horse's id keeps hitting what players actually see.
            Agent reported = ResolveRegisteredHorse(
                agent,
                riderIdentityScopeId,
                data.MountData);
            if (reported != null && !ReferenceEquals(reported, agent.MountAgent)
                && reported.IsActive() && reported.RiderAgent == null)
            {
                Agent previous = agent.MountAgent;
                if (previous != null)
                {
                    _interpolator.Forget(previous);
                }
                agent.MountAgent = reported;
                LogMountLink("switch", agent, reported, "registered");
                RestoreLocallyControlledMount(previous);
            }
        }
    }

    // CR-RUT8F diagnostics: one line per MountAgent write on a puppet, with both agents' age since they were
    // registered, to tell a link to a half-built horse from a death applied to a half-built partner.
    private void LogMountLink(string linkCase, Agent rider, Agent horse, string horseSource)
    {
        Guid riderId = agentRegistry.TryGetAgentInfo(rider, out var riderInfo) ? riderInfo.AgentId : Guid.Empty;
        Guid horseId = horse != null && agentRegistry.TryGetAgentInfo(horse, out var horseInfo)
            ? horseInfo.AgentId
            : Guid.Empty;
        Logger.Information(
            "[MountDiag] SyncMountState {Case:l}: riderId={RiderId} riderIndex={RiderIndex} horseId={HorseId} " +
            "horseIndex={HorseIndex} horseActive={HorseActive} horseRiderIndex={HorseRiderIndex} " +
            "horseSource={HorseSource:l} riderSpawnAgeSec={RiderSpawnAge:0.000} " +
            "horseSpawnAgeSec={HorseSpawnAge:0.000} time={Time:0.000}",
            linkCase,
            riderId,
            rider.Index,
            horseId,
            horse?.Index ?? -1,
            horse?.IsActive() ?? false,
            horse?.RiderAgent?.Index ?? -1,
            horseSource,
            PuppetSpawnAge.Seconds(agentRegistry, rider),
            PuppetSpawnAge.Seconds(agentRegistry, horse),
            rider.Mission?.CurrentTime ?? -1f);
    }

    // A locally driven rider needs a live horse controller; so does a locally authoritative loose horse.
    // Do not wake a locally owned horse while another controller's active rider is driving it remotely.
    private void EnsureLocallyDrivenMountController(Agent agent)
    {
        Agent mount = agent.IsMount ? agent : agent.MountAgent;
        if (mount == null || !mount.IsActive() || mount.Mission != Mission.Current) return;
        if (_syntheticMountTurns.ContainsKey(mount)) return;
        if (mount.RiderAgent is Agent rider && rider.IsActive()
            && !agentRegistry.IsLocallyControlled(rider)) return;
        if (mount.Controller != AgentControllerType.AI)
        {
            mount.SetMaximumSpeedLimit(-1f, isMultiplier: false);
            puppetMountStateRepairer.PrepareForAiControl(mount);
            mount.Controller = AgentControllerType.AI;
        }
    }

    private void RestoreLocallyControlledMount(Agent mount)
    {
        if (mount == null || !mount.IsActive() || mount.Mission != Mission.Current) return;
        if (agentRegistry.TryGetAgentInfo(mount, out _)
            && !agentRegistry.IsLocallyControlled(mount))
        {
            puppetMountStateRepairer.PreserveRiderlessPuppet(mount);
            return;
        }
        mount.SetMaximumSpeedLimit(-1f, isMultiplier: false);
        if (mount.Controller != AgentControllerType.AI)
        {
            puppetMountStateRepairer.PrepareForAiControl(mount);
            mount.Controller = AgentControllerType.AI;
        }
    }

    /// <summary>
    /// Whether an owned, active, registered agent's movement is broadcast as its OWN packet. Troops always
    /// are. A registered MOUNT is only while it has no live rider: a ridden horse's pose rides in its rider's
    /// MountData (a second stream would fight it), but a masterless one has nothing else driving it — without
    /// its own packets each client's local horse AI wanders its copy and the positions diverge, so its owner
    /// stays authoritative over it the same way it is for a troop. (Public and static so the selection rule is
    /// testable headless; called under the poll's IsActive guard.)
    /// </summary>
    public static bool ShouldBroadcastMovement(Agent agent)
    {
        if (!agent.IsMount) return true;
        return !(agent.RiderAgent is Agent rider && rider.IsActive());
    }

    // The local agent behind a mount's network id; null when the id is empty/unknown or resolves to a
    // non-mount (a stale id after the registry entry was replaced).
    private Agent ResolveRegisteredHorse(
        Agent rider,
        string riderIdentityScopeId,
        AgentMountData mountData)
    {
        var identity = new MountIdentity(
            riderIdentityScopeId,
            mountData);
        if (resolvedMountIdentities.TryGetValue(
                rider,
                out ResolvedMountIdentity cached) &&
            cached.Identity.Equals(identity) &&
            cached.Mount != null &&
            cached.Mount.IsActive())
        {
            return cached.Mount;
        }

        resolvedMountIdentities.Remove(rider);

        CoopAgentInfo info = null;
        bool found;
        if (mountData.MountMovementId != 0)
        {
            string identityScopeId =
                mountData.MountIdentityScopeId ?? riderIdentityScopeId;
            found = agentRegistry.TryGetAgentInfo(
                identityScopeId, mountData.MountMovementId, out info);
        }
        else
        {
            found = mountData.MountAgentId != Guid.Empty &&
                    agentRegistry.TryGetAgentInfo(mountData.MountAgentId, out info);
        }

        Agent mount = found && info?.Agent != null && info.Agent.IsMount
            ? info.Agent
            : null;
        if (mount != null && mount.IsActive())
        {
            resolvedMountIdentities[rider] = new ResolvedMountIdentity
            {
                Identity = identity,
                Mount = mount
            };
        }
        else
        {
            resolvedMountIdentities.Remove(rider);
        }
        return mount;
    }

    // Capture the horse identity and its own revision together, independently of the rider revision.
    private void GetRegisteredMountIdentity(
        Agent agent,
        string riderIdentityScopeId,
        out ushort movementId,
        out string identityScopeId,
        out Guid agentId,
        out long? authorityRevision)
    {
        movementId = 0;
        identityScopeId = null;
        agentId = Guid.Empty;
        authorityRevision = null;

        var mount = agent.MountAgent;
        if (mount != null && agentRegistry.TryGetAgentInfo(mount, out var mountInfo))
        {
            authorityRevision = mountInfo.AuthorityRevision;
            if (mountInfo.MovementId == 0)
            {
                agentId = mountInfo.AgentId;
                return;
            }

            movementId = mountInfo.MovementId;
            if (mountInfo.MovementScopeId != riderIdentityScopeId)
                identityScopeId = mountInfo.MovementScopeId;
        }
    }

    private void Handle_PeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        RemoveRecipientMovementState(payload.What.ControllerId);
        // Defensive: if this controller still has a party registered, we missed its earlier departure —
        // clear it so the fresh join re-spawns instead of being deduped as "already registered".
        RemoveControllerParty(payload.What.ControllerId, "peer entered (stale cleanup)");
    }

    private void Handle_PeerLeft(MessagePayload<MissionPeerLeft> payload)
    {
        RemoveRecipientMovementState(payload.What.ControllerId);
        RemoveControllerParty(payload.What.ControllerId, "peer left");
    }

    private void Handle_PeerDisconnected(MessagePayload<MissionPeerDisconnected> payload)
    {
        RemoveRecipientMovementState(payload.What.ControllerId);
        RemoveControllerParty(payload.What.ControllerId, "peer disconnected");
    }

    private void RemoveRecipientMovementState(string controllerId)
    {
        if (string.IsNullOrEmpty(controllerId)) return;
        GameThread.RunSafe(() =>
        {
            if (_disposed) return;
            recipientMovementStates.Remove(controllerId);
            DeckMovementProbe.RemoveRecipient(controllerId);
            movementBatchSender.RemoveRecipient(controllerId);
        });
    }

    // Despawn and deregister every agent of the controller's party/parties, then drop the parties. A
    // self id is ignored (our own party is managed locally). No-ops when nothing is registered, and is
    // idempotent — so the mesh NetworkLeaveMission path and this server-mediated path can both fire.
    private void RemoveControllerParty(string controllerId, string reason)
    {
        if (string.IsNullOrEmpty(controllerId)) return;

        if (controllerId == controllerIdProvider.ControllerId) return;

        // BattleAuthorityMigrator owns battle withdrawal because it can distinguish the player's party from
        // NPC forces the departed host was running. Skip this location-style all-controller cleanup.
        if (BattleSpawnGate.IsCoopBattleActive) return;

        // Same fork for settlement missions (SR-015): LocationAuthorityMigrator despawns only the departed
        // controller's player and companion agents; its host-owned NPC puppets survive for migration,
        // so this all-agents sweep would fade the whole crowd out with its host.
        if (locationAuthorityState.IsCoopLocationMissionActive) return;

        bool sceneActive = Mission.Current != null;

        int removedAgentCount = 0;
        foreach (var agentInfo in agentRegistry.GetAgents(controllerId))
        {
            // Fade the visible agent out only when a scene is still active — a disconnect on leave
            // often arrives mid-teardown with Mission.Current already null.
            if (sceneActive)
            {
                Agent agent = agentInfo.Agent;
                GameThread.RunSafe(() =>
                {
                    if (Mission.Current == null) return;
                    if (agent != null && agent.IsActive() && agent.Health > 0)
                    {
                        bool hideMount = agent.HasMount && agent.MountAgent != null && agent.MountAgent.IsActive();
                        agent.FadeOut(false, hideMount);
                    }
                });
            }

            agentRegistry.RemoveAgent(agentInfo.Agent);
            removedAgentCount++;
        }
        Logger.Information("[LocationSync] {reason} {ControllerId}: removed {AgentCount} agents (fadedOut={fadedOut})",
            reason, controllerId, removedAgentCount, sceneActive);
    }
}
