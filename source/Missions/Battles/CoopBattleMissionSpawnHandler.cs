using System;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using SandBox.Missions.MissionLogics;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Localization;

namespace Missions.Battles;

/// <summary>
/// Coop replacement for <see cref="SandBoxBattleMissionSpawnHandler"/>: sizes each side from the whole side's
/// authoritative totals, then clamps each result to what THIS client's supplier owns (its party, plus the AI/enemy
/// side for the host). The engine's battle-size cap and wave split are joint across both sides, so both are sized in
/// one pass once both reserves land: at <see cref="AfterStart"/> if already present, else held at zero until
/// <see cref="OnMissionTick"/> sees them, so a late side ends up identical to an on-time one.
/// </summary>
public class CoopBattleMissionSpawnHandler : SandBoxMissionSpawnHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopBattleMissionSpawnHandler>();
    internal static TextObject InvalidPlayerReserveMessage =>
        new TextObject("{=str_coop_battle_reserve_not_received}" +
            "Unable to start the battle because your party's troop reserve was not received. Returning to the campaign map.");

    // Hold this long for a still-in-flight reserve before sizing with whatever landed. A dropped or server-rejected
    // reserve request would otherwise never populate a supplier, and the deployment controller (which gates on
    // IsSized) would wedge on the loading screen forever. A partial response degrades to a one-sided battle; a
    // zero-troop response cannot produce a valid battle and is terminated through the normal mission lifecycle.
    private const float ReserveHoldDeadlineSeconds = 15f;

    // Native "no limit" wave count; see CreateSharedBattleSpawnSettings.
    internal const int SharedMaximumReinforcementWaveCount = 0;

    private readonly CoopTroopSupplier _defenderSupplier;
    private readonly CoopTroopSupplier _attackerSupplier;
    private readonly IMessageBroker _messageBroker;
    private readonly BattleSideEnum _playerSide;
    private readonly bool _isSallyOut;

    // Latched once the sides are sized jointly; both are held at zero until then.
    private bool _sized;

    // Time spent holding both sides while a reserve is in flight (only accrues on the held path).
    private float _heldSeconds;
    private bool _invalidBattleAbortRequested;

    // Both suppliers can be populated before joint Init runs. Deployment waits for Init to finish.
    public bool IsSized => _sized;
    internal long AppliedAllocationRevision { get; private set; }

    public CoopBattleMissionSpawnHandler(CoopTroopSupplier defenderSupplier, CoopTroopSupplier attackerSupplier,
        IMessageBroker messageBroker, BattleSideEnum playerSide, bool isSallyOut = false)
    {
        _defenderSupplier = defenderSupplier;
        _attackerSupplier = attackerSupplier;
        _messageBroker = messageBroker;
        _playerSide = playerSide;
        _isSallyOut = isSallyOut;
    }

    public override void AfterStart()
    {
        _missionAgentSpawnLogic.SetSpawnHorses(BattleSideEnum.Defender, !_mapEvent.IsSiegeAssault);
        _missionAgentSpawnLogic.SetSpawnHorses(BattleSideEnum.Attacker,
            !_mapEvent.IsSiegeAssault && !_isSallyOut);

        var captured = ReadSizing();
        var sizing = captured.Sizing;

        if (sizing.Ready)
        {
            bool hasLocalPlayerOrigin = HasLocalPlayerOrigin();
            if (sizing.SizeNow && HasValidMissionSizing(sizing) && hasLocalPlayerOrigin)
            {
                // On-time (common): both reserves present, so size before the first tick.
                RunJointInit(captured);
                _sized = true;
                Logger.Information("[BattleSync] Coop spawn sized on start: Defender={Def}, Attacker={Atk}", sizing.DefenderTotal, sizing.AttackerTotal);
                return;
            }

            // Wait for the retained hero when its origin was already supplied, within the existing deadline.
            AddHeldPhases();
            Logger.Error("[BattleSync] Holding deployment because battle cannot be sized yet (BattleSize={BattleSize}, HasLocalPlayerOrigin={HasLocalPlayerOrigin}, Def total={Def}, Atk total={Atk})",
                sizing.BattleSize, hasLocalPlayerOrigin, sizing.DefenderTotal, sizing.AttackerTotal);
            return;
        }

        // A reserve is still in flight — hold both sides at zero until OnMissionTick sizes them (or the deadline).
        AddHeldPhases();
        Logger.Warning("[BattleSync] Coop spawn handler started before reserves arrived (Def populated={Def}, Atk populated={Atk}) — sizing on tick once both land",
            sizing.DefenderPopulated, sizing.AttackerPopulated);
    }

    // Size once both suppliers populate, then latch. If a reserve never lands, size what arrived after
    // ReserveHoldDeadlineSeconds, or end the mission when there is no valid size or local player origin.
    // The server finalizes a field battle with an empty side. A mid-battle migration re-feed re-populates an
    // already-sized supplier and is left to ReinforcementFielder, which can distinguish newly-owned parties with no
    // adopted live agents without disturbing the initial phase sizing.
    public override void OnMissionTick(float dt)
    {
        if (_sized)
            ReconcileRefreshedAllocation();

        base.OnMissionTick(dt);
        if (_sized || _invalidBattleAbortRequested) return;

        var captured = ReadSizing();
        var sizing = captured.Sizing;
        _heldSeconds += dt;
        bool shouldContinueHolding = ShouldContinueHolding(sizing);
        if (shouldContinueHolding) return;

        if (!HasValidMissionSizing(sizing) || !HasLocalPlayerOrigin())
        {
            AbortInvalidBattle(sizing);
            return;
        }

        AcceptMissingReserveSides(sizing);

        // Ready, or the deadline expired with a partial/missing reserve. At least one combatant exists here,
        // so the joint Init cannot hit its invalid 0/0 split.
        RunJointInit(captured);
        LogSizingCompleted(sizing);
        _sized = true;
    }

    private bool ShouldContinueHolding(SideSizing sizing)
    {
        return _heldSeconds < ReserveHoldDeadlineSeconds
            && (!sizing.Ready || !sizing.HasAnyTroops || !HasLocalPlayerOrigin());
    }

    private bool HasValidMissionSizing(SideSizing sizing)
    {
        if (!sizing.HasValidBattleSize) return false;
        if (!_isSallyOut) return true;

        var targets = CalculateSallyOutTargets(
            sizing.DefenderTotal, sizing.AttackerTotal, sizing.BattleSize);
        return targets.DefenderTotal + targets.AttackerTotal > 0;
    }

    // The native deployment controller dereferences InitialPlayerAgent after spawning. Without the local
    // player's authoritative origin, keep IsSized false and end through the attached mission lifecycle.
    private void AbortInvalidBattle(SideSizing sizing)
    {
        _invalidBattleAbortRequested = true;
        var playerPartyId = GetLocalPlayerPartyId();
        Logger.Error("[BattleSync] Local player origin missing from battle reserves (side={Side}, party={PartyId}, Def populated={DefP}, Atk populated={AtkP}); ending invalid mission",
            _playerSide, playerPartyId, sizing.DefenderPopulated, sizing.AttackerPopulated);
        var relief = Mission.GetMissionBehavior<SiegeReliefDeployment>();
        if (relief != null)
            Mission.GetMissionBehavior<CoopBattleController>()?.SiegeDeployment.ReportRefused(relief);
        _messageBroker.Publish(this, new ShowLocalizedInformation(InvalidPlayerReserveMessage));

        base.Mission.EndMission();
    }

    private bool HasLocalPlayerOrigin()
    {
        var supplier = _playerSide == BattleSideEnum.Attacker ? _attackerSupplier : _defenderSupplier;
        if (!supplier.WasPlayerHeroSupplied()
            && HasLocalPlayerOrigin(_playerSide, GetLocalPlayerPartyId(), _defenderSupplier, _attackerSupplier)) return true;
        var mission = base.Mission;
        return mission?.GetMissionBehavior<CoopBattleController>()?.HasRetainedPlayerAgent(mission.InitialPlayerAgent) == true;
    }

    internal bool HasSuppliedPlayerOrigin(BattleAgentSpawnData data)
    {
        if (data == null || data.Side != _playerSide || data.MapEventPartyId != GetLocalPlayerPartyId()) return false;
        var supplier = _playerSide == BattleSideEnum.Attacker ? _attackerSupplier : _defenderSupplier;
        return supplier.IsTroopAlreadySupplied(data.MapEventPartyId, data.CharacterId, data.TroopSeed);
    }

    private string GetLocalPlayerPartyId()
    {
        var playerSupplier = _playerSide == BattleSideEnum.Attacker ? _attackerSupplier : _defenderSupplier;
        return playerSupplier.PlayerPartyId;
    }

    internal static bool HasLocalPlayerOrigin(BattleSideEnum playerSide, string playerPartyId,
        CoopTroopSupplier defenderSupplier, CoopTroopSupplier attackerSupplier)
    {
        var playerSupplier = playerSide == BattleSideEnum.Attacker ? attackerSupplier : defenderSupplier;
        return playerSupplier.GetRemainingForParty(playerPartyId) > 0;
    }

    // This is the one point where an empty side becomes intentional rather than merely late. Record exactly
    // which reserve timed out so the controller can eventually release BattleEndLogic and the depletion patch
    // can call only that side depleted; the populated side must still field an agent.
    private static void AcceptMissingReserveSides(SideSizing sizing)
    {
        if (sizing.Ready) return;
        if (!sizing.DefenderPopulated)
            BattleSpawnGate.AcceptMissingReserveSide(BattleSideEnum.Defender);
        if (!sizing.AttackerPopulated)
            BattleSpawnGate.AcceptMissingReserveSide(BattleSideEnum.Attacker);
    }

    private static void LogSizingCompleted(SideSizing sizing)
    {
        if (sizing.Ready)
            Logger.Information("[BattleSync] Reserves landed after start; sized sides jointly: Defender={Def}, Attacker={Atk}", sizing.DefenderTotal, sizing.AttackerTotal);
        else
            Logger.Warning("[BattleSync] Reserves incomplete after {Sec}s hold (Def populated={DefP}, Atk populated={AtkP}) — sizing with what landed: Defender={Def}, Attacker={Atk}",
                ReserveHoldDeadlineSeconds, sizing.DefenderPopulated, sizing.AttackerPopulated, sizing.DefenderTotal, sizing.AttackerTotal);
    }

    // Keep each side's totals, owner share and revision together even if a refresh arrives during native Init.
    internal BattleSizing ReadSizing()
    {
        var defender = _defenderSupplier.CaptureAllocationSnapshot();
        var attacker = _attackerSupplier.CaptureAllocationSnapshot();
        int battleSize = ResolveBattleSize(defender.IsPopulated, defender.BattleSize, attacker.IsPopulated, attacker.BattleSize);
        var sizing = new SideSizing(defender.IsPopulated, attacker.IsPopulated, defender.SideTotalTroops,
            attacker.SideTotalTroops, battleSize);
        return new BattleSizing(defender, attacker, sizing,
            MatchingAllocationRevision(defender.Revision, attacker.Revision));
    }

    internal static int ResolveBattleSize(bool defenderPopulated, int defenderBattleSize,
        bool attackerPopulated, int attackerBattleSize)
    {
        if (defenderPopulated && attackerPopulated)
            return defenderBattleSize > 0 && defenderBattleSize == attackerBattleSize ? defenderBattleSize : 0;
        if (defenderPopulated)
            return Math.Max(0, defenderBattleSize);
        if (attackerPopulated)
            return Math.Max(0, attackerBattleSize);
        return 0;
    }

    private SideTargets CalculateSideTargets(SideSizing sizing, MissionSpawnSettings settings)
    {
        if (_isSallyOut)
        {
            return CalculateSallyOutTargets(sizing.DefenderTotal, sizing.AttackerTotal, sizing.BattleSize);
        }

        var targets = ReinforcementFielder.RecoveryTargets.Calculate(
            sizing.DefenderTotal,
            sizing.AttackerTotal,
            sizing.BattleSize,
            settings.MaximumBattleSideRatio,
            settings.DefenderAdvantageFactor);
        return new SideTargets(sizing.DefenderTotal, sizing.AttackerTotal, targets.Defenders, targets.Attackers);
    }

    // Re-run the engine's Init with the authoritative totals. Clear the placeholder phases first because
    // InitWithSinglePhase appends, and the sally-out controller may also have initialized phases before reserves land.
    internal void RunJointInit(BattleSizing captured)
    {
        var contexts = _missionAgentSpawnLogic._battleSideSpawnContexts;
        _defenderSupplier.NativeReservations = new NativeTroopReservations(contexts[(int)BattleSideEnum.Defender]);
        _attackerSupplier.NativeReservations = new NativeTroopReservations(contexts[(int)BattleSideEnum.Attacker]);

        var sizing = captured.Sizing;
        var defender = captured.DefenderSnapshot;
        var attacker = captured.AttackerSnapshot;
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Defender].Clear();
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Attacker].Clear();
        _missionAgentSpawnLogic._numberOfTroopsInTotal[(int)BattleSideEnum.Defender] = 0;
        _missionAgentSpawnLogic._numberOfTroopsInTotal[(int)BattleSideEnum.Attacker] = 0;

        var authoritativeSettings = _isSallyOut
            ? CreateSallyOutSpawnSettings()
            : CreateSharedBattleSpawnSettings();
        var targets = CalculateSideTargets(sizing, authoritativeSettings);

        _missionAgentSpawnLogic.InitWithSinglePhase(targets.DefenderTotal, targets.AttackerTotal,
            targets.DefenderInitial, targets.AttackerInitial, spawnDefenders: true, spawnAttackers: true,
            in authoritativeSettings);
        if (_isSallyOut)
            _missionAgentSpawnLogic.SetCustomReinforcementSpawnTimer(
                new SallyOutReinforcementSpawnTimer(1f, 90f, 15f, 5));

        GuaranteePlayerInitialSlots(defender.PlayerOwnedPartyCount, attacker.PlayerOwnedPartyCount);
        ClampPhasesToOwnedShare(BattleSideEnum.Defender, defender);
        ClampPhasesToOwnedShare(BattleSideEnum.Attacker, attacker);

        // Init leaves both sides spawn-active; the native path clears them after Init but nothing does here, so
        // restore it — else SetupTeams's first side spawns both at once and the per-side freeze misses one.
        _missionAgentSpawnLogic.SetSpawnTroops(BattleSideEnum.Defender, spawnTroops: false);
        _missionAgentSpawnLogic.SetSpawnTroops(BattleSideEnum.Attacker, spawnTroops: false);
        AppliedAllocationRevision = captured.Revision;

        // An ally can reclaim its party during Init, before deployment tries to reserve the initial quota.
        ReconcileRefreshedAllocation();
    }

    internal BattleSizeState CaptureBattleSizeState()
    {
        var captured = ReadSizing();
        var sizing = captured.Sizing;
        var settings = _isSallyOut ? CreateSallyOutSpawnSettings() : CreateSharedBattleSpawnSettings();
        var targets = CalculateSideTargets(sizing, settings);

        return new BattleSizeState(
            _sized,
            sizing.DefenderTotal,
            sizing.AttackerTotal,
            sizing.BattleSize,
            targets.DefenderInitial,
            targets.AttackerInitial,
            captured.Revision);
    }

    // A refresh arrives one side at a time, and Revision stays 0 until both suppliers hold the same one, so a
    // half-arrived refresh is skipped. Each side keeps its initial quota only until its first spawn.
    internal void ReconcileRefreshedAllocation()
    {
        var captured = ReadSizing();
        if (captured.Revision <= AppliedAllocationRevision || !captured.Sizing.HasValidBattleSize)
            return;

        var defenderSnapshot = captured.DefenderSnapshot;
        var attackerSnapshot = captured.AttackerSnapshot;

        BattleSpawnGate.RestoreReserveSide(BattleSideEnum.Defender);
        BattleSpawnGate.RestoreReserveSide(BattleSideEnum.Attacker);

        var settings = _missionAgentSpawnLogic.SpawnSettings;
        var targets = CalculateSideTargets(captured.Sizing, settings);
        int defenderInitial = targets.DefenderInitial;
        int attackerInitial = targets.AttackerInitial;
        int defenderLifetimeTarget = CalculateLifetimeTarget(targets.DefenderTotal, defenderInitial,
            settings.ReinforcementWavePercentage, settings.MaximumReinforcementWaveCount);
        int attackerLifetimeTarget = CalculateLifetimeTarget(targets.AttackerTotal, attackerInitial,
            settings.ReinforcementWavePercentage, settings.MaximumReinforcementWaveCount);

        bool initialPending = !_missionAgentSpawnLogic.IsInitialSpawnOver;
        if (initialPending)
            AdjustInitialAllocations(defenderInitial, attackerInitial, defenderLifetimeTarget, attackerLifetimeTarget,
                defenderSnapshot.PlayerOwnedPartyCount, attackerSnapshot.PlayerOwnedPartyCount,
                out defenderInitial, out attackerInitial);

        ReconcileSideQuota(BattleSideEnum.Defender, defenderSnapshot, defenderLifetimeTarget, defenderInitial, initialPending);
        ReconcileSideQuota(BattleSideEnum.Attacker, attackerSnapshot, attackerLifetimeTarget, attackerInitial, initialPending);

        AppliedAllocationRevision = captured.Revision;
        Logger.Information("[BattleSync] Reconciled refreshed native quotas: Defender={Def}, Attacker={Atk}",
            _missionAgentSpawnLogic.DefenderActivePhase.TotalSpawnNumber,
            _missionAgentSpawnLogic.AttackerActivePhase.TotalSpawnNumber);
    }

    internal static long MatchingAllocationRevision(long defenderRevision, long attackerRevision)
        => defenderRevision > 0 && defenderRevision == attackerRevision ? defenderRevision : 0;

    private void ReconcileSideQuota(BattleSideEnum side, CoopTroopSupplier.AllocationSnapshot allocation,
        int sideLifetimeTarget, int sideInitialTarget, bool initialPending)
    {
        var phase = _missionAgentSpawnLogic._phases[(int)side][0];
        int ownedLifetimeTarget = allocation.OwnedShareOf(sideLifetimeTarget);
        int reserved = _missionAgentSpawnLogic._battleSideSpawnContexts[(int)side].ReservedTroopsCount;
        ReconcilePhaseQuota(
            phase,
            sideLifetimeTarget: sideLifetimeTarget,
            sideInitialTarget: sideInitialTarget,
            ownedLifetimeTarget: ownedLifetimeTarget,
            ownedInitialTarget: allocation.OwnedShareOf(sideInitialTarget),
            supplied: allocation.SuppliedTroops,
            reserved: reserved,
            initialPending: initialPending);

        _missionAgentSpawnLogic._numberOfTroopsInTotal[(int)side] = ownedLifetimeTarget;
    }

    internal static int CalculateLifetimeTarget(int sideTotal, int initialTarget, float wavePercentage,
        int maximumWaveCount)
    {
        initialTarget = Math.Min(Math.Max(0, initialTarget), Math.Max(0, sideTotal));
        int remaining = Math.Max(0, sideTotal - initialTarget);
        if (maximumWaveCount > 0)
        {
            int waveSize = Math.Max(1, (int)(initialTarget * wavePercentage));
            remaining = Math.Min(remaining, waveSize * maximumWaveCount);
        }
        return initialTarget + remaining;
    }

    // CheckDeployment skips plan creation when the returning side has no initial wave.
    internal void PrepareReturningReserve(BattleSideEnum side)
    {
        var team = BattleTeams.Resolve(side);
        if (_missionAgentSpawnLogic.DeploymentPlan is not DefaultMissionDeploymentPlan plan || plan.IsReinforcementPlanMade(team))
            return;

        // Make the missing initial plan without notifying deployment views that have already been removed.
        // The out overload reads the real plan even when CoopEmptyTeamDeploymentPatch overrides the spawn check.
        if (!plan.IsPlanMade(team, out _))
            plan.MakeDeploymentPlanAux(team);

        _missionAgentSpawnLogic.MakeTeamPlans(team, Array.Empty<MissionFormationSpawnData>());
    }

    internal void ReconcileReturningReserve(BattleSideEnum side)
    {
        var supplier = side == BattleSideEnum.Attacker ? _attackerSupplier : _defenderSupplier;
        // Claimed origins now belong to recovery. Leave only unclaimed troops for native waves.
        _missionAgentSpawnLogic.GetActivePhaseForSide(side).RemainingSpawnNumber = supplier.NumTroopsNotSupplied;
    }

    internal static void ReconcilePhaseLifetimeQuota(MissionSpawnPhase phase, int refreshedOwnedTarget,
        int supplied, int reserved)
    {
        if (phase == null) return;

        // The native total includes troops from parties that have since left this owner's reserve.
        int committed = Math.Max(0, supplied - reserved);
        int remaining = Math.Max(0, refreshedOwnedTarget - committed);
        phase.RemainingSpawnNumber = remaining;
        phase.TotalSpawnNumber = committed + remaining;
    }

    internal static void ReconcilePhaseQuota(MissionSpawnPhase phase, int sideLifetimeTarget, int sideInitialTarget,
        int ownedLifetimeTarget, int ownedInitialTarget, int supplied, int reserved, bool initialPending)
    {
        if (initialPending && phase.InitialSpawnedNumber == 0)
        {
            // Reserved origins still count toward the initial spawn. Only previously fielded troops are spent.
            AdjustPhaseToOwnedShare(sideLifetimeTarget, sideInitialTarget, ownedLifetimeTarget, ownedInitialTarget,
                supplied - reserved, out phase.TotalSpawnNumber, out phase.InitialSpawnNumber,
                out phase.RemainingSpawnNumber);
            return;
        }

        ReconcilePhaseLifetimeQuota(phase, ownedLifetimeTarget, supplied, reserved);
    }

    private void GuaranteePlayerInitialSlots(int defenderPlayers, int attackerPlayers)
    {
        var defender = _missionAgentSpawnLogic.DefenderActivePhase;
        var attacker = _missionAgentSpawnLogic.AttackerActivePhase;
        AdjustInitialAllocations(
            defender.InitialSpawnNumber,
            attacker.InitialSpawnNumber,
            defender.TotalSpawnNumber,
            attacker.TotalSpawnNumber,
            defenderPlayers,
            attackerPlayers,
            out var defenderInitial,
            out var attackerInitial);
        defender.InitialSpawnNumber = defenderInitial;
        defender.RemainingSpawnNumber = defender.TotalSpawnNumber - defenderInitial;
        attacker.InitialSpawnNumber = attackerInitial;
        attacker.RemainingSpawnNumber = attacker.TotalSpawnNumber - attackerInitial;
    }

    internal static void AdjustInitialAllocations(
        int defenderInitial,
        int attackerInitial,
        int defenderTotal,
        int attackerTotal,
        int defenderPlayers,
        int attackerPlayers,
        out int adjustedDefenders,
        out int adjustedAttackers)
    {
        adjustedDefenders = defenderInitial;
        adjustedAttackers = attackerInitial;
        int defenderMinimum = Math.Min(defenderPlayers, defenderTotal);
        int attackerMinimum = Math.Min(attackerPlayers, attackerTotal);

        int transfer = Math.Min(Math.Max(0, defenderMinimum - adjustedDefenders),
            Math.Max(0, adjustedAttackers - attackerMinimum));
        adjustedDefenders += transfer;
        adjustedAttackers -= transfer;

        transfer = Math.Min(Math.Max(0, attackerMinimum - adjustedAttackers),
            Math.Max(0, adjustedDefenders - defenderMinimum));
        adjustedAttackers += transfer;
        adjustedDefenders -= transfer;
    }

    // Retained agents already consumed supply; only the unspent owner share needs new native origins.
    internal void ClampPhasesToOwnedShare(BattleSideEnum side, CoopTroopSupplier.AllocationSnapshot allocation)
    {
        foreach (var phase in _missionAgentSpawnLogic._phases[(int)side])
        {
            AdjustPhaseToOwnedShare(
                phase.TotalSpawnNumber,
                phase.InitialSpawnNumber,
                allocation.OwnedShareOf(phase.TotalSpawnNumber),
                allocation.OwnedShareOf(phase.InitialSpawnNumber),
                allocation.SuppliedTroops,
                out var total,
                out var initial,
                out var remaining);
            phase.TotalSpawnNumber = total;
            phase.InitialSpawnNumber = initial;
            phase.RemainingSpawnNumber = remaining;
        }
    }

    internal static void AdjustPhaseToOwnedShare(
        int sideTotal,
        int sideInitial,
        int ownedTotal,
        int ownedInitial,
        int supplied,
        out int total,
        out int initial,
        out int remaining)
    {
        supplied = Math.Max(0, supplied);
        total = Math.Max(0, ReachableSpawnNumber(sideTotal, ownedTotal) - supplied);
        initial = Math.Min(total, Math.Max(0, ReachableSpawnNumber(sideInitial, ownedInitial) - supplied));
        remaining = total - initial;
    }

    /// <summary>
    /// The largest spawn target this client can actually reach: never more than the side needs, and never more
    /// than the supplier will hand over when asked for that many.
    /// </summary>
    internal static int ReachableSpawnNumber(int sideNumber, int ownedShareOfSideNumber)
        => Math.Min(sideNumber, ownedShareOfSideNumber);

    /// <summary>
    /// The field and siege spawn policy every owner applies. It is the native sandbox wave policy with two
    /// changes: initial troops use FreeAllocation because the server-authored battle size already set them, and
    /// the wave count is unlimited (the native default) instead of this client's "Reinforcement Waves" option.
    /// That option caps a phase's lifetime spawns, so a client set to 3 waves stranded its owned reserves
    /// while other owners in the same battle fielded all of theirs. The shared battle size, not a wave count,
    /// bounds how many agents are alive at once.
    /// </summary>
    internal static MissionSpawnSettings CreateSharedBattleSpawnSettings()
    {
        var sandbox = CreateSandBoxBattleWaveSpawnSettings();
        return new MissionSpawnSettings(
            MissionSpawnSettings.InitialSpawnMethod.FreeAllocation,
            sandbox.ReinforcementTroopsTimingMethod,
            sandbox.ReinforcementTroopsSpawnMethod,
            sandbox.GlobalReinforcementInterval,
            sandbox.ReinforcementBatchPercentage,
            sandbox.DesiredReinforcementPercentage,
            sandbox.ReinforcementWavePercentage,
            SharedMaximumReinforcementWaveCount,
            sandbox.DefenderReinforcementBatchPercentage,
            sandbox.AttackerReinforcementBatchPercentage,
            sandbox.DefenderAdvantageFactor,
            sandbox.MaximumBattleSideRatio);
    }

    internal static MissionSpawnSettings CreateSallyOutSpawnSettings()
        => SallyOutMissionController.CreateSallyOutSpawnSettings(0.01f, 0.1f);

    private SideTargets CalculateSallyOutTargets(
        int defenderTotal, int attackerTotal, int battleSize)
    {
        if (Mission.GetMissionBehavior<SallyOutMissionController>() == null)
            return default;

        return CalculateSallyOutTargetsFromBattleSize(defenderTotal, attackerTotal, battleSize);
    }

    internal static SideTargets CalculateSallyOutTargetsFromBattleSize(
        int defenderTotal, int attackerTotal, int battleSize)
    {
        const float defenderRatio = 0.25f;
        const float attackerRatio = 1f - defenderRatio;
        defenderTotal = Math.Min(defenderTotal, (int)(battleSize * defenderRatio));
        attackerTotal = Math.Min(attackerTotal, (int)(battleSize * attackerRatio));

        float attackerToDefenderRatio = attackerRatio / defenderRatio;
        if ((float)attackerTotal / defenderTotal <= attackerToDefenderRatio)
        {
            defenderTotal = Math.Min((int)(attackerTotal / attackerToDefenderRatio), defenderTotal);
        }
        else
        {
            attackerTotal = Math.Min((int)(defenderTotal * attackerToDefenderRatio), attackerTotal);
        }

        int initialPerSide = (int)Math.Ceiling((defenderTotal + attackerTotal) * 0.1f);
        return new SideTargets(
            defenderTotal,
            attackerTotal,
            Math.Min(defenderTotal, initialPerSide),
            Math.Min(attackerTotal, initialPerSide));
    }

    // Zero phases so the first tick has active phases to read (else DefenderActivePhase NREs), without feeding Init
    // a 0/0 total. Clear first because the sally-out controller initializes its native phases before this handler.
    private void AddHeldPhases()
    {
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Defender].Clear();
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Attacker].Clear();
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Defender].Add(new MissionSpawnPhase());
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Attacker].Add(new MissionSpawnPhase());
    }

    /// <summary>Whole-side total and initial targets, before the owned share is applied.</summary>
    internal readonly struct SideTargets
    {
        public readonly int DefenderTotal;
        public readonly int AttackerTotal;
        public readonly int DefenderInitial;
        public readonly int AttackerInitial;

        public SideTargets(int defenderTotal, int attackerTotal, int defenderInitial, int attackerInitial)
        {
            DefenderTotal = defenderTotal;
            AttackerTotal = attackerTotal;
            DefenderInitial = defenderInitial;
            AttackerInitial = attackerInitial;
        }
    }

    /// <summary>One capture of both supplier snapshots, with sizing and the matching revision derived from them.</summary>
    internal readonly struct BattleSizing
    {
        public readonly CoopTroopSupplier.AllocationSnapshot DefenderSnapshot;
        public readonly CoopTroopSupplier.AllocationSnapshot AttackerSnapshot;
        public readonly SideSizing Sizing;
        public readonly long Revision;

        public BattleSizing(CoopTroopSupplier.AllocationSnapshot defender,
            CoopTroopSupplier.AllocationSnapshot attacker, SideSizing sizing, long revision)
        {
            DefenderSnapshot = defender;
            AttackerSnapshot = attacker;
            Sizing = sizing;
            Revision = revision;
        }
    }

    /// <summary>
    /// Snapshot of both suppliers plus the joint sizing derived from it (unit-testable — pure over its readings).
    /// Ready = both reserves landed; SizeNow additionally requires a positive combined total, so Init is never
    /// handed a 0/0 battle-size split.
    /// </summary>
    public readonly struct SideSizing
    {
        public readonly bool DefenderPopulated;
        public readonly bool AttackerPopulated;
        public readonly int DefenderTotal;
        public readonly int AttackerTotal;
        public readonly int BattleSize;

        public SideSizing(bool defenderPopulated, bool attackerPopulated, int defenderTotal, int attackerTotal,
            int battleSize)
        {
            DefenderPopulated = defenderPopulated;
            AttackerPopulated = attackerPopulated;
            DefenderTotal = defenderTotal;
            AttackerTotal = attackerTotal;
            BattleSize = battleSize;
        }

        // Both reserves landed: commit the joint sizing now (else keep holding both sides at zero).
        public bool Ready => DefenderPopulated && AttackerPopulated;

        // Ready and at least one side has troops: run the real Init (a positive sum avoids Init's 0/0 NaN).
        public bool SizeNow => Ready && DefenderTotal + AttackerTotal > 0 && BattleSize > 0;

        public bool HasValidBattleSize => BattleSize > 0;

        /// <summary>Whether a timeout can safely degrade to a one-sided sizing instead of empty/empty.</summary>
        public bool HasAnyTroops => DefenderTotal + AttackerTotal > 0;
    }

    internal readonly struct BattleSizeState
    {
        public readonly bool IsSized;
        public readonly int DefenderTotal;
        public readonly int AttackerTotal;
        public readonly int BattleSize;
        public readonly int DefenderTarget;
        public readonly int AttackerTarget;
        public readonly long AllocationRevision;

        public BattleSizeState(
            bool isSized,
            int defenderTotal,
            int attackerTotal,
            int battleSize,
            int defenderTarget,
            int attackerTarget,
            long allocationRevision)
        {
            IsSized = isSized;
            DefenderTotal = defenderTotal;
            AttackerTotal = attackerTotal;
            BattleSize = battleSize;
            DefenderTarget = defenderTarget;
            AttackerTarget = attackerTarget;
            AllocationRevision = allocationRevision;
        }
    }
}
