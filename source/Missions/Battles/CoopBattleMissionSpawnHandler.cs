using System;
using Common.Logging;
using Common.Messaging;
using GameInterface;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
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
/// Coop replacement for <see cref="SandBoxBattleMissionSpawnHandler"/>: sizes each side to what THIS client's
/// supplier owns (its party, plus the AI/enemy side for the host), not the full side the native handler waits on
/// and never fills. The engine's battle-size cap and wave split are joint across both sides, so both are sized in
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
    private long _appliedAllocationRevision;

    // Time spent holding both sides while a reserve is in flight (only accrues on the held path).
    private float _heldSeconds;
    private bool _invalidBattleAbortRequested;
    private long _emptySideAbortRevision;

    // Gated on by CoopBattleDeploymentMissionController: a game-thread latch, not the suppliers' network-thread
    // IsPopulated (which could read true mid-frame before Init has actually sized).
    public bool IsSized => _sized;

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

        var sizing = ReadSizing(out var defender, out var attacker);

        if (sizing.Ready)
        {
            if (sizing.SizeNow && HasValidMissionSizing(sizing) && HasLocalPlayerOrigin())
            {
                // On-time (common): both reserves present, so size before the first tick.
                RunJointInit(sizing, defender, attacker);
                _sized = true;
                Logger.Information("[BattleSync] Coop spawn sized on start: Defender={Def}, Attacker={Atk}", sizing.DefenderOwned, sizing.AttackerOwned);
                return;
            }

            // Wait for the retained hero when its origin was already supplied, within the existing deadline.
            AddHeldPhases();
            Logger.Error("[BattleSync] Holding deployment for invalid battle reserves (Def total={Def}, Atk total={Atk})",
                sizing.DefenderOwned, sizing.AttackerOwned);
            return;
        }

        // A reserve is still in flight — hold both sides at zero until OnMissionTick sizes them (or the deadline).
        AddHeldPhases();
        Logger.Warning("[BattleSync] Coop spawn handler started before reserves arrived (Def populated={Def}, Atk populated={Atk}) — sizing on tick once both land",
            sizing.DefenderPopulated, sizing.AttackerPopulated);
    }

    // Size once both suppliers populate, then latch. If a reserve never lands, size a usable partial response
    // after ReserveHoldDeadlineSeconds; if no combatant exists, end the invalid mission instead. A mid-battle
    // migration re-feed re-populates an already-sized supplier and is left to ReinforcementFielder, which can
    // distinguish newly-owned parties with no adopted live agents without disturbing the initial phase sizing.
    public override void OnMissionTick(float dt)
    {
        if (_sized)
            ReconcileRefreshedAllocation();

        base.OnMissionTick(dt);
        if (_sized || _invalidBattleAbortRequested) return;

        // The server can decline an empty-side abort after a late join. Wait for both halves of its refresh.
        var sizing = ReadSizing(out var defender, out var attacker);
        long revision = MatchingAllocationRevision(defender.Revision, attacker.Revision);
        if (_emptySideAbortRevision > 0 && revision <= _emptySideAbortRevision) return;

        _heldSeconds += dt;
        bool shouldContinueHolding = ShouldContinueHolding(sizing);
        if (shouldContinueHolding) return;

        if (!HasValidMissionSizing(sizing) || !HasLocalPlayerOrigin())
        {
            AbortInvalidBattle(sizing, revision);
            return;
        }

        AcceptMissingReserveSides(sizing);

        // Ready, or the deadline expired with a partial/missing reserve. At least one combatant exists here,
        // so the joint Init cannot hit its invalid 0/0 split.
        RunJointInit(sizing, defender, attacker);
        LogSizingCompleted(sizing);
        _sized = true;
    }

    private bool ShouldContinueHolding(SideSizing sizing)
    {
        return _heldSeconds < ReserveHoldDeadlineSeconds
            && (!sizing.Ready || !sizing.HasAnyOwnedTroops || !HasLocalPlayerOrigin());
    }

    private bool HasValidMissionSizing(SideSizing sizing)
    {
        if (!sizing.HasValidBattleSize || HasEmptyFieldBattleSide(sizing)) return false;
        if (!_isSallyOut) return true;

        var targets = CalculateSallyOutSizing(
            sizing.DefenderOwned, sizing.AttackerOwned, sizing.BattleSize);
        return targets.DefenderTotal + targets.AttackerTotal > 0;
    }

    // Only the server's side totals can rule out enemy puppets. An unanswered reserve still has its timeout path.
    private bool HasEmptyFieldBattleSide(SideSizing sizing)
        => sizing.Ready && (sizing.DefenderOwned == 0 || sizing.AttackerOwned == 0) && _mapEvent.IsFieldBattle;

    private void AbortInvalidBattle(SideSizing sizing, long revision)
    {
        if (HasEmptyFieldBattleSide(sizing))
        {
            // Only the elected host can finalize. A successor can still request it after promotion.
            if (revision == 0 || !base.Mission.GetMissionBehavior<CoopBattleController>().Session.IsLocalHost) return;
            _emptySideAbortRevision = revision;
            _messageBroker.Publish(this, new MapEventFinalizeAttempted(_mapEvent, onlyIfSideEmpty: true));
            return;
        }

        _invalidBattleAbortRequested = true;
        var playerPartyId = GetLocalPlayerPartyId();
        Logger.Error("[BattleSync] Local player origin missing from battle reserves (side={Side}, party={PartyId}, Def populated={DefP}, Atk populated={AtkP}); ending invalid mission",
            _playerSide, playerPartyId, sizing.DefenderPopulated, sizing.AttackerPopulated);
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
            Logger.Information("[BattleSync] Reserves landed after start; sized sides jointly: Defender={Def}, Attacker={Atk}", sizing.DefenderOwned, sizing.AttackerOwned);
        else
            Logger.Warning("[BattleSync] Reserves incomplete after {Sec}s hold (Def populated={DefP}, Atk populated={AtkP}) — sizing with what landed: Defender={Def}, Attacker={Atk}",
                ReserveHoldDeadlineSeconds, sizing.DefenderPopulated, sizing.AttackerPopulated, sizing.DefenderOwned, sizing.AttackerOwned);
    }

    // Keep each side's totals, owner share and revision together even if a refresh arrives during native Init.
    private SideSizing ReadSizing(out CoopTroopSupplier.AllocationSnapshot defender,
        out CoopTroopSupplier.AllocationSnapshot attacker)
    {
        defender = _defenderSupplier.CaptureAllocationSnapshot();
        attacker = _attackerSupplier.CaptureAllocationSnapshot();
        int battleSize = ResolveBattleSize(defender.IsPopulated, defender.BattleSize, attacker.IsPopulated, attacker.BattleSize);
        return new SideSizing(defender.IsPopulated, attacker.IsPopulated, defender.SideTotalTroops,
            attacker.SideTotalTroops, battleSize);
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

    // Re-run the engine's Init with the authoritative totals. Clear the placeholder phases first because
    // InitWithSinglePhase appends, and the sally-out controller may also have initialized phases before reserves land.
    private void RunJointInit(SideSizing sizing, CoopTroopSupplier.AllocationSnapshot defender,
        CoopTroopSupplier.AllocationSnapshot attacker)
    {
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Defender].Clear();
        _missionAgentSpawnLogic._phases[(int)BattleSideEnum.Attacker].Clear();
        _missionAgentSpawnLogic._numberOfTroopsInTotal[(int)BattleSideEnum.Defender] = 0;
        _missionAgentSpawnLogic._numberOfTroopsInTotal[(int)BattleSideEnum.Attacker] = 0;

        MissionSpawnSettings authoritativeSettings;
        int defenderTotal;
        int attackerTotal;
        int defenderInitial;
        int attackerInitial;
        if (_isSallyOut)
        {
            var targets = CalculateSallyOutSizing(
                sizing.DefenderOwned, sizing.AttackerOwned, sizing.BattleSize);
            defenderTotal = targets.DefenderTotal;
            attackerTotal = targets.AttackerTotal;
            defenderInitial = targets.DefenderInitial;
            attackerInitial = targets.AttackerInitial;
            authoritativeSettings = CreateSallyOutSpawnSettings();
        }
        else
        {
            authoritativeSettings = CreateSharedBattleSpawnSettings();
            var targets = ReinforcementFielder.RecoveryTargets.Calculate(
                sizing.DefenderOwned,
                sizing.AttackerOwned,
                sizing.BattleSize,
                authoritativeSettings.MaximumBattleSideRatio,
                authoritativeSettings.DefenderAdvantageFactor);
            defenderTotal = sizing.DefenderOwned;
            attackerTotal = sizing.AttackerOwned;
            defenderInitial = targets.Defenders;
            attackerInitial = targets.Attackers;
        }

        _missionAgentSpawnLogic.InitWithSinglePhase(defenderTotal, attackerTotal,
            defenderInitial, attackerInitial, spawnDefenders: true, spawnAttackers: true,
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
        _appliedAllocationRevision = MatchingAllocationRevision(defender.Revision, attacker.Revision);

        // An ally can reclaim its party during Init, before deployment tries to reserve the initial quota.
        ReconcileRefreshedAllocation();
    }

    internal BattleSizeState CaptureBattleSizeState()
    {
        SideSizing sizing = ReadSizing(out var defenderSnapshot, out var attackerSnapshot);
        int defenderTarget;
        int attackerTarget;
        if (_isSallyOut)
        {
            var targets = CalculateSallyOutSizing(
                sizing.DefenderOwned, sizing.AttackerOwned, sizing.BattleSize);
            defenderTarget = targets.DefenderInitial;
            attackerTarget = targets.AttackerInitial;
        }
        else
        {
            var settings = CreateSharedBattleSpawnSettings();
            var targets = ReinforcementFielder.RecoveryTargets.Calculate(
                sizing.DefenderOwned,
                sizing.AttackerOwned,
                sizing.BattleSize,
                settings.MaximumBattleSideRatio,
                settings.DefenderAdvantageFactor);
            defenderTarget = targets.Defenders;
            attackerTarget = targets.Attackers;
        }

        return new BattleSizeState(
            _sized,
            sizing.DefenderOwned,
            sizing.AttackerOwned,
            sizing.BattleSize,
            defenderTarget,
            attackerTarget,
            MatchingAllocationRevision(defenderSnapshot.Revision, attackerSnapshot.Revision));
    }

    // Apply a complete pair together. Each side keeps its initial quota only until its first spawn.
    private void ReconcileRefreshedAllocation()
    {
        var defenderSnapshot = _defenderSupplier.CaptureAllocationSnapshot();
        var attackerSnapshot = _attackerSupplier.CaptureAllocationSnapshot();
        long allocationRevision = MatchingAllocationRevision(defenderSnapshot.Revision, attackerSnapshot.Revision);
        if (allocationRevision <= _appliedAllocationRevision
            || defenderSnapshot.BattleSize <= 0
            || defenderSnapshot.BattleSize != attackerSnapshot.BattleSize)
            return;

        BattleSpawnGate.RestoreReserveSide(BattleSideEnum.Defender);
        BattleSpawnGate.RestoreReserveSide(BattleSideEnum.Attacker);

        var settings = _missionAgentSpawnLogic.SpawnSettings;
        int defenderLifetimeTarget;
        int attackerLifetimeTarget;
        int defenderInitial;
        int attackerInitial;
        if (_isSallyOut)
        {
            var targets = CalculateSallyOutSizing(
                defenderSnapshot.SideTotalTroops,
                attackerSnapshot.SideTotalTroops,
                defenderSnapshot.BattleSize);
            defenderLifetimeTarget = targets.DefenderTotal;
            attackerLifetimeTarget = targets.AttackerTotal;
            defenderInitial = targets.DefenderInitial;
            attackerInitial = targets.AttackerInitial;
        }
        else
        {
            var targets = ReinforcementFielder.RecoveryTargets.Calculate(
                defenderSnapshot.SideTotalTroops,
                attackerSnapshot.SideTotalTroops,
                defenderSnapshot.BattleSize,
                settings.MaximumBattleSideRatio,
                settings.DefenderAdvantageFactor);
            defenderInitial = targets.Defenders;
            attackerInitial = targets.Attackers;
            defenderLifetimeTarget = CalculateLifetimeTarget(
                defenderSnapshot.SideTotalTroops,
                targets.Defenders,
                settings.ReinforcementWavePercentage,
                settings.MaximumReinforcementWaveCount);
            attackerLifetimeTarget = CalculateLifetimeTarget(
                attackerSnapshot.SideTotalTroops,
                targets.Attackers,
                settings.ReinforcementWavePercentage,
                settings.MaximumReinforcementWaveCount);
        }

        bool initialPending = !_missionAgentSpawnLogic.IsInitialSpawnOver;
        if (initialPending)
            AdjustInitialAllocations(defenderInitial, attackerInitial, defenderLifetimeTarget, attackerLifetimeTarget,
                defenderSnapshot.PlayerOwnedPartyCount, attackerSnapshot.PlayerOwnedPartyCount,
                out defenderInitial, out attackerInitial);

        ReconcileSideQuota(BattleSideEnum.Defender, defenderSnapshot, defenderLifetimeTarget, defenderInitial, initialPending);
        ReconcileSideQuota(BattleSideEnum.Attacker, attackerSnapshot, attackerLifetimeTarget, attackerInitial, initialPending);

        _appliedAllocationRevision = allocationRevision;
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
        if (initialPending && phase.InitialSpawnedNumber == 0)
        {
            // Reserved origins still count toward the initial spawn. Only previously fielded troops are spent.
            AdjustPhaseToOwnedShare(sideLifetimeTarget, sideInitialTarget, ownedLifetimeTarget,
                allocation.OwnedShareOf(sideInitialTarget), allocation.SuppliedTroops - reserved,
                out phase.TotalSpawnNumber, out phase.InitialSpawnNumber, out phase.RemainingSpawnNumber);
        }
        else
        {
            ReconcilePhaseLifetimeQuota(phase, ownedLifetimeTarget, allocation.SuppliedTroops, reserved);
        }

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

    internal static void ReconcilePhaseLifetimeQuota(MissionSpawnPhase phase, int refreshedOwnedTarget,
        int supplied, int reserved)
    {
        if (phase == null) return;

        int nativeSpawned = Math.Max(0, phase.TotalSpawnNumber - phase.RemainingSpawnNumber);
        int consumedSupply = Math.Max(0, supplied - reserved);
        int committed = Math.Max(nativeSpawned, consumedSupply);
        int remaining = Math.Max(0, refreshedOwnedTarget - committed);
        phase.RemainingSpawnNumber = remaining;
        phase.TotalSpawnNumber = committed + remaining;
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
    private void ClampPhasesToOwnedShare(BattleSideEnum side, CoopTroopSupplier.AllocationSnapshot allocation)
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

    private static int ReachableSpawnNumber(int sideNumber, CoopTroopSupplier supplier)
        => ReachableSpawnNumber(sideNumber, supplier.OwnedShareOf(sideNumber));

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

    private SallyOutSizing CalculateSallyOutSizing(
        int defenderTotal, int attackerTotal, int battleSize)
    {
        if (Mission.GetMissionBehavior<SallyOutMissionController>() == null)
            return default;

        return CalculateSallyOutSizingFromBattleSize(defenderTotal, attackerTotal, battleSize);
    }

    internal static SallyOutSizing CalculateSallyOutSizingFromBattleSize(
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
        return new SallyOutSizing(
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

    internal readonly struct SallyOutSizing
    {
        public readonly int DefenderTotal;
        public readonly int AttackerTotal;
        public readonly int DefenderInitial;
        public readonly int AttackerInitial;

        public SallyOutSizing(int defenderTotal, int attackerTotal, int defenderInitial, int attackerInitial)
        {
            DefenderTotal = defenderTotal;
            AttackerTotal = attackerTotal;
            DefenderInitial = defenderInitial;
            AttackerInitial = attackerInitial;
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
        public readonly int DefenderOwned;
        public readonly int AttackerOwned;
        public readonly int BattleSize;

        public SideSizing(bool defenderPopulated, bool attackerPopulated, int defenderOwned, int attackerOwned,
            int battleSize)
        {
            DefenderPopulated = defenderPopulated;
            AttackerPopulated = attackerPopulated;
            DefenderOwned = defenderOwned;
            AttackerOwned = attackerOwned;
            BattleSize = battleSize;
        }

        // Both reserves landed: commit the joint sizing now (else keep holding both sides at zero).
        public bool Ready => DefenderPopulated && AttackerPopulated;

        // Ready and at least one side owns troops: run the real Init (a positive sum avoids Init's 0/0 NaN).
        public bool SizeNow => Ready && DefenderOwned + AttackerOwned > 0 && BattleSize > 0;

        public bool HasValidBattleSize => BattleSize > 0;

        /// <summary>Whether a timeout can safely degrade to a one-sided sizing instead of empty/empty.</summary>
        public bool HasAnyOwnedTroops => DefenderOwned + AttackerOwned > 0;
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
