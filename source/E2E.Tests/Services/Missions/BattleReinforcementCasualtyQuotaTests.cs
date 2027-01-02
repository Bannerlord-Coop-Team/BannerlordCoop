using System;
using System.Collections.Generic;
using System.Linq;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.ObjectManager;
using Missions.Battles;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// BR-073 (Reinforcement Spawning): reinforcements spawn during battle when eligible troops remain. The live
/// stall (battle 406, 2026-07-15 21:25): after the initial battle-size allotment (600 per client), no
/// reinforcement ever spawned while 1400 eligible reserves remained. The engine's wave formula is driven
/// entirely by the supplier's casualty counter — <c>MissionBattleSideSpawnContext.NumberOfActiveTroops =
/// _numSpawnedTroops - supplier.NumRemovedTroops</c>, and <c>ComputeWaveBatch</c> only requests a wave once
/// <c>InitialSpawnedNumber - NumberActiveTroops</c> reaches the wave size. The native feedback chain is
/// <c>BattleAgentLogic.OnAgentRemoved → origin.SetKilled/SetWounded/SetRouted → supplier.OnTroop*</c>; the
/// coop prefix (<see cref="BattleAgentLogicHitRewardPatch.OnAgentRemovedPrefix"/>) faithfully calls the origin
/// hooks, but <see cref="CoopAgentOrigin"/>'s three casualty hooks are empty, so
/// <see cref="CoopTroopSupplier.NumRemovedTroops"/> is frozen at 0 and the engine never asks for another
/// troop. These tests pin the missing origin→supplier feedback (seed-scoped, one-shot per origin) and the
/// native contract the fix relies on. Also covers <see cref="MissionSpawnCapacityPatch.ClampReinforcements"/>.
/// </summary>
public class BattleReinforcementCasualtyQuotaTests : MissionTestEnvironment
{
    public BattleReinforcementCasualtyQuotaTests(ITestOutputHelper output) : base(output) { }

    private static TroopReserveEntry[] Entries(string characterId, int count, int seedBase = 500)
    {
        var entries = new TroopReserveEntry[count];
        for (int i = 0; i < count; i++)
            entries[i] = new TroopReserveEntry(seedBase + i, characterId, formationClass: 0);
        return entries;
    }

    /// <summary>A populated supplier whose origins resolve a real registered character. The party id is
    /// deliberately unresolvable — the casualty hooks under test don't need a party, and the origins then
    /// take the simple (party-less) path through the removal prefix.</summary>
    private static CoopTroopSupplier CreateSuppliedSupplier(IObjectManager objectManager, string characterId, int reserveCount,
        int battleSize = 1000)
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, objectManager, new BattleAgentBudget());
        supplier.SetReserve(new[] { new PartyReserve("unresolvable-party", 0, Entries(characterId, reserveCount)) },
            sideTotal: reserveCount, playerOwnedParties: 0, authoritativeBattleSize: battleSize);
        return supplier;
    }

    [Fact]
    [Trait("Requirement", "BR-031")]
    public void MigrationRecovery_ClaimsMissingOrigins_WhenServerPointerIsAlreadyExhausted()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();

        client.Call(() =>
        {
            var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
            var entries = Entries(characterId, count: 10);
            // A failed lookup must not strand the later seeds behind the server's pointer.
            entries[1] = new TroopReserveEntry(501, "missing-character", 0);
            supplier.SetReserve(new[]
            {
                new PartyReserve("unresolvable-party", suppliedCount: 10, entries: entries),
            }, sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);

            int count = supplier.ClaimRecoveryTroops(
                "unresolvable-party",
                new Dictionary<string, int> { [characterId] = 3 },
                seed => false, new HashSet<int> { 500, 501, 502, 503 });

            Assert.Equal(3, count);
            Assert.Equal(new[] { 500, 502, 503 }, supplier.GetPendingRecovery().Select(origin => origin.UniqueSeed));
            Assert.Equal(10, Assert.Single(supplier.GetCommittedSupplyByParty()).committed);
        });
    }

    [Fact]
    public void Recovery_SkipsNativeSeedsAndOnlyNativeCasualtiesAdvanceTheWave()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        client.Call(() =>
        {
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 3);
            var native = Assert.IsType<CoopAgentOrigin>(Assert.Single(supplier.SupplyTroops(1)));
            supplier.ClaimRecoveryTroops("unresolvable-party", new Dictionary<string, int>(),
                _ => false, new HashSet<int> { 500, 501, 502 });

            var recovered = supplier.GetPendingRecovery();
            Assert.Equal(new[] { 501, 502 }, recovered.Select(origin => origin.UniqueSeed));
            supplier.CompleteRecovery(recovered[0]);
            recovered[0].SetKilled();
            Assert.Equal(0, supplier.NumRemovedTroops);
            native.SetKilled();
            Assert.Equal(1, supplier.NumRemovedTroops);
        });
    }

    [Fact]
    public void DroppingAPartyMidRecovery_FlushesUpToTheFirstQueuedTroop()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        client.Call(() =>
        {
            const string partyId = "unresolvable-party";
            var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, client.ObjectManager, new BattleAgentBudget());
            var reserve = new[] { new PartyReserve(partyId, suppliedCount: 2, entries: Entries(characterId, count: 5)) };
            supplier.SetReserve(reserve, sideTotal: 10, playerOwnedParties: 1, authoritativeBattleSize: 12);
            supplier.ClaimRecoveryTroops(partyId, new Dictionary<string, int> { [characterId] = 3 },
                seed => seed < 502, new HashSet<int>());
            Assert.True(supplier.TryPeekRecovery(partyId, out var recovered));
            supplier.CompleteRecovery(recovered);

            supplier.SetReserve(reserve, sideTotal: 10, playerOwnedParties: 1, authoritativeBattleSize: 12);
            Assert.Equal(3, Assert.Single(supplier.GetCommittedSupplyByParty()).committed);
            var flush = Assert.Single(supplier.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 10,
                playerOwnedParties: 2, authoritativeBattleSize: 12));
            Assert.Equal(3, flush.Committed);
            Assert.False(supplier.TryPeekRecovery(partyId, out _));
        });
    }

    /// <summary>
    /// The exact call the coop death path makes for a kill — <c>origin.SetKilled()</c>, as
    /// <c>OnAgentRemovedPrefix</c> does for <c>AgentState.Killed</c> — must advance the supplier's removed
    /// quota, exactly once per origin (the one-shot latch native <c>PartyGroupAgentOrigin</c> has via
    /// <c>_isRemoved</c>).
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-073")]
    public void OwnTroopKilled_AdvancesSupplierRemovedQuota()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();

        client.Call(() =>
        {
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 10);
            var origins = supplier.SupplyTroops(3).Cast<CoopAgentOrigin>().ToList();
            Assert.Equal(3, origins.Count);
            Assert.Equal(0, supplier.NumRemovedTroops);

            origins[0].SetKilled();
            Assert.Equal(1, supplier.NumRemovedTroops);

            // One-shot per origin: a duplicate removal report must not double-count the same troop.
            origins[0].SetKilled();
            Assert.Equal(1, supplier.NumRemovedTroops);
        });
    }

    /// <summary>
    /// The two non-kill removal states the prefix routes (<c>Unconscious → SetWounded</c>, otherwise
    /// <c>SetRouted</c>) must advance the same quota — <c>NumRemovedTroops</c> is wounded+killed+routed.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-073")]
    public void OwnTroopWoundedAndRouted_AdvanceSupplierRemovedQuota()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();

        client.Call(() =>
        {
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 10);
            var origins = supplier.SupplyTroops(3).Cast<CoopAgentOrigin>().ToList();
            Assert.Equal(3, origins.Count);

            origins[0].SetWounded();
            origins[1].SetRouted(false);
            Assert.Equal(2, supplier.NumRemovedTroops);
        });
    }

    /// <summary>
    /// The full replicated-death seam, not just the origin in isolation: an agent whose origin came from the
    /// side's <see cref="CoopTroopSupplier"/> is removed as Killed through the REAL coop prefix
    /// (<see cref="BattleAgentLogicHitRewardPatch.OnAgentRemovedPrefix"/>, which fires for native and
    /// replicated removals alike) — the supplier's quota must advance.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-073")]
    public void AgentRemovedPrefix_KilledState_ReachesSupplierQuota()
    {
        using var fixture = new MissionEngineFixture();
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();

        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 5);
            var origin = (CoopAgentOrigin)supplier.SupplyTroops(1).Single();

            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
            var team = new MockTeam(BattleSideEnum.Defender);
            var agent = mock.SpawnAgent(new AgentBuildData(character)
                .Controller(AgentControllerType.AI).Team(team.Shell).TroopOrigin(origin));

            BattleAgentLogicHitRewardPatch.OnAgentRemovedPrefix(null, agent, null, AgentState.Killed, default);

            Assert.Equal(1, supplier.NumRemovedTroops);
        });
    }

    /// <summary>
    /// The seed-scoping invariant the fix must keep (green today, must STAY green): a casualty on an origin
    /// the local supplier does NOT own — a puppet origin, built exactly as <c>PuppetSpawner</c> /
    /// <c>ReinforcementFielder</c> build them, with no supplier linkage and a foreign seed — must not count
    /// against the local side's quota. On the non-fielding client that side's <c>_numSpawnedTroops</c> is 0,
    /// so counting puppet deaths would drive <c>NumberOfActiveTroops</c> negative and corrupt
    /// <c>IsSideDepleted</c> and the wave math.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-073")]
    public void PuppetOriginCasualty_DoesNotCountAgainstForeignSupplier()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();

        client.Call(() =>
        {
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 2);
            supplier.SupplyTroops(2);

            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));

            // A foreign owner's puppet: no supplier linkage, a seed the local supplier does not own.
            var puppetOrigin = new CoopAgentOrigin(character, null, -1, null, new UniqueTroopDescriptor(999999));
            puppetOrigin.SetKilled();
            puppetOrigin.SetWounded();
            puppetOrigin.SetRouted(false);

            Assert.Equal(0, supplier.NumRemovedTroops);
        });
    }

    /// <summary>
    /// The reinforcement-pull assertion, against the REAL native per-side engine: a
    /// <see cref="MissionBattleSideSpawnContext"/> wrapped around a real <see cref="CoopTroopSupplier"/> that
    /// spawned its 600-troop initial allotment (the live BattleSize), with the sandbox Wave settings
    /// (wavePct 0.5). Casualties through the coop death path must open the wave gate at 300 — the batch the
    /// engine then reserves via <c>SupplyTroops</c> and spawns with <c>isReinforcement: true</c> — and stay
    /// closed at 299.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-073")]
    public void WaveBatchGate_UnlocksWhenRemovedQuotaReachesWaveSize()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();

        client.Call(() =>
        {
            // The live shape: 1500 owned, 600 spawned initially (BattleSize option 600), 900 wave-eligible.
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 1500);
            var origins = supplier.SupplyTroops(600).Cast<CoopAgentOrigin>().ToList();
            Assert.Equal(600, origins.Count);

            // The sandbox battle wave settings (SandBoxBattleMissionSpawnHandler.CreateSandBoxBattleWaveSpawnSettings).
            var settings = new MissionSpawnSettings(
                MissionSpawnSettings.InitialSpawnMethod.BattleSizeAllocating,
                MissionSpawnSettings.ReinforcementTimingMethod.GlobalTimer,
                MissionSpawnSettings.ReinforcementSpawnMethod.Wave,
                globalReinforcementInterval: 3f,
                reinforcementWavePercentage: 0.5f,
                maximumReinforcementWaveCount: 3);

            var context = new MissionBattleSideSpawnContext(
                new StubBattleSpawnLogic(settings), BattleSideEnum.Defender, supplier, isPlayerSide: true);
            context._numSpawnedTroops = 600; // the initial allotment this side spawned

            var phase = new MissionSpawnPhase { InitialSpawnedNumber = 600, RemainingSpawnNumber = 900 };

            // 299 casualties through the coop death path: the wave gate stays closed (wave size is 300)...
            for (int i = 0; i < 299; i++)
                origins[i].SetKilled();
            phase.NumberActiveTroops = context.NumberOfActiveTroops; // PhaseTick's per-tick copy
            Assert.Equal(0, context.ComputeWaveBatch(phase));

            // ...and the 300th opens it: the engine's next pull requests a full 300-troop wave.
            origins[299].SetKilled();
            phase.NumberActiveTroops = context.NumberOfActiveTroops;
            Assert.Equal(300, context.ComputeWaveBatch(phase));
        });
    }

    [Fact]
    public void ClampReinforcements_CountsOnlyActiveHumansAgainstTheBattleSize()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var troop = Game.Current.PlayerTroop;
            var defender = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.DefenderTeam.Shell));
            mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell));
            var budget = new BattleAgentBudget();

            // No mount yet: live equals active humans, so this pins the shortcut bound.
            Assert.Equal(1, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 3, number: 2));

            var mount = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(mount, out var horse));
            horse.IsHuman = false;

            Assert.Equal(2, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 5, number: 2)); // 3 live fit: shortcut
            Assert.Equal(1, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 3, number: 2)); // the mount takes no slot
            Assert.Equal(0, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 2, number: 2)); // both humans fill it
            Assert.True(AgentMirror.TryGet(defender, out var removed));
            removed.IsActive = false;
            Assert.Equal(1, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 2, number: 2)); // one slot freed
            Assert.Equal(1, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 3, number: 1)); // room for 2, never more than asked
            Assert.Equal(2, MissionSpawnCapacityPatch.ClampReinforcements(mock.Shell, budget, battleSize: 0, number: 2)); // no battle size yet: left to the render clamp
        });
    }

    [Fact]
    public void ReinforcementDrip_AtTheBattleSize_KeepsTheReservedTroops()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var troop = Game.Current.PlayerTroop;
            mock.SpawnAgent(new AgentBuildData(troop).Team(mock.DefenderTeam.Shell));
            mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell));
            var supplier = CreateSuppliedSupplier(client.ObjectManager, characterId, reserveCount: 2, battleSize: 2);
            var context = new MissionBattleSideSpawnContext(
                new StubBattleSpawnLogic(default), BattleSideEnum.Defender, supplier, isPlayerSide: true);
            context._reservedTroops.AddRange(supplier.SupplyTroops(2));
            BattleSpawnGate.BeginBattle("battle-size-drip");
            try
            {
                // The two active humans already fill the battle size, so the native one-troop drip spawns nothing.
                Assert.Equal(0, context.SpawnTroops(1, isReinforcement: true));
                Assert.Equal(2, context.ReservedTroopsCount);
            }
            finally
            {
                BattleSpawnGate.EndBattle();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "BR-033")]
    public void ReturningOwner_ReclaimsQueuedTroopsBeforeTheHostAcknowledgesTheRefresh()
    {
        const string battleId = "pending-wave";
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Defender, client.ObjectManager, new BattleAgentBudget());
        var kept = new PartyReserve("kept", 0, Entries(characterId, 2, seedBase: 200));
        var returning = new PartyReserve("returning", 0, Entries(characterId, 3, seedBase: 100));
        CoopAgentOrigin fielded = null!;
        var context = new MissionBattleSideSpawnContext(
            new StubBattleSpawnLogic(default), supplier.Side, supplier, isPlayerSide: true);
        supplier.NativeReservations = new NativeTroopReservations(context);
        CoopTroopSupplierRegistry.Register(supplier);
        try
        {
            client.Call(() =>
            {
                supplier.SetReserve(new[] { returning, kept }, 5, 0, 1000);
                fielded = Assert.IsType<CoopAgentOrigin>(Assert.Single(supplier.SupplyTroops(1)));
                context._numSpawnedTroops = 1;
                context.SetSpawnWithHorses(false);
                context.ReserveTroops(3);
                foreach (var origin in context._reservedTroops)
                    context._reinforcementTroopFormationAssignments.Add(origin, 0);
                context._reinforcementSpawnedUnitCountPerFormation[0].troopCount = 3;
                context.ReinforcementSpawnActive = true;
                context._reinforcementBatchPriority = 3f;
                context._reinforcementBatchSize = 3;
                context.UpdateReinforcementQuotaRequirement(0);
                Assert.Equal(3, context.ReinforcementQuotaRequirement);
                Assert.Equal(1, supplier.GetCommittedSupplyByParty().Single(p => p.partyId == "returning").committed);
            });

            client.SimulateMessage(Server.NetPeer, new NetworkBattleTroopReserve(battleId, (int)supplier.Side,
                new[] { kept }, 5, 0, 2, 1000, flushRequested: true), markGameThread: false);
            Assert.Equal(3, context.ReservedTroopsCount);
            client.PumpGameThread();

            var ack = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleSupplyProgress>(),
                message => message.MapEventId == battleId && message.IsFlush);
            var entry = Assert.Single(ack.Entries);
            Assert.Equal("returning", entry.PartyId);
            Assert.Equal(1, entry.SuppliedCount);
            var remaining = Assert.IsType<CoopAgentOrigin>(Assert.Single(context._reservedTroops));
            Assert.Equal(200, remaining.UniqueSeed);
            var assignment = Assert.Single(context._reinforcementTroopFormationAssignments);
            Assert.Same(remaining, assignment.Key);
            Assert.Equal(0, assignment.Value);
            Assert.Equal(1, context._reinforcementSpawnedUnitCountPerFormation[0].troopCount);
            Assert.True(context.ReinforcementSpawnActive);
            Assert.True(context.ReinforcementBatchPriority > 0f);
            Assert.Equal(1, context.ReinforcementQuotaRequirement);
            Assert.Equal(1, supplier.NumTroopsNotSupplied);

            var phase = new MissionSpawnPhase { TotalSpawnNumber = 5, InitialSpawnedNumber = 1, RemainingSpawnNumber = 4 };
            var allocation = supplier.CaptureAllocationSnapshot();
            CoopBattleMissionSpawnHandler.ReconcilePhaseLifetimeQuota(phase, allocation.TotalTroops,
                allocation.SuppliedTroops, context.ReservedTroopsCount);
            Assert.Equal(2, phase.RemainingSpawnNumber);
            fielded.SetKilled();
            Assert.Equal(0, context.NumberOfActiveTroops);

            client.Call(() => supplier.SetReserve(Array.Empty<PartyReserve>(), 5, 0, 1000));
            Assert.Empty(context._reservedTroops);
            Assert.Empty(context._reinforcementTroopFormationAssignments);
            Assert.Equal(0, context._reinforcementSpawnedUnitCountPerFormation[0].troopCount);
            Assert.False(context.ReinforcementSpawnActive);
            Assert.Equal(0f, context.ReinforcementBatchPriority);
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(battleId);
        }
    }

    [Fact]
    [Trait("Requirement", "BR-033")]
    public void TroopsDroppedFromTheNativeQueue_AreRecoverableWhenThePartyComesBack()
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        client.Call(() =>
        {
            var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, client.ObjectManager, new BattleAgentBudget());
            var returning = new PartyReserve("returning", suppliedCount: 1, entries: Entries(characterId, 3, seedBase: 100));
            var context = new MissionBattleSideSpawnContext(
                new StubBattleSpawnLogic(default), supplier.Side, supplier, isPlayerSide: true);
            supplier.NativeReservations = new NativeTroopReservations(context);
            supplier.SetReserve(new[] { returning }, 3, 0, 1000);
            context.SetSpawnWithHorses(false);
            context.ReserveTroops(2);
            Assert.Equal(2, context.ReservedTroopsCount);

            supplier.SetReserve(Array.Empty<PartyReserve>(), 3, 0, 1000);
            Assert.Empty(context._reservedTroops);
            supplier.SetReserve(new[] { returning }, 3, 0, 1000);
            supplier.ClaimRecoveryTroops(returning.PartyId, new Dictionary<string, int>(), _ => false, new HashSet<int>());

            Assert.Equal(new[] { 101, 102 }, supplier.GetPendingRecovery().Select(origin => origin.UniqueSeed));
        });
    }

    /// <summary>Minimal spawn-logic stand-in for the per-side context: only <c>SpawnSettings</c> is read by
    /// the wave-batch computation under test.</summary>
    internal sealed class StubBattleSpawnLogic : IBattleMissionAgentSpawnLogic
    {
        private readonly MissionSpawnSettings settings;

        public StubBattleSpawnLogic(MissionSpawnSettings settings) => this.settings = settings;

        public int TotalSpawnNumber => 0;
        public int BattleSize => 0;
        public int NumberOfAgents => 0;
        public MissionSpawnPhase DefenderActivePhase => null!;
        public MissionSpawnPhase AttackerActivePhase => null!;
        public ref readonly MissionSpawnSettings SpawnSettings => ref settings;
        public IMissionDeploymentPlan DeploymentPlan => null!;
        public BattleSideEnum PlayerSide => BattleSideEnum.Defender;
        public void StartSpawner(BattleSideEnum side) { }
        public void StopSpawner(BattleSideEnum side) { }
        public bool IsSideSpawnEnabled(BattleSideEnum side) => true;
        public bool IsSideDepleted(BattleSideEnum side) => false;
        public float GetReinforcementInterval(BattleSideEnum side = BattleSideEnum.None) => 3f;
        public IEnumerable<IAgentOriginBase> GetAllTroopsForSide(BattleSideEnum side) => Array.Empty<IAgentOriginBase>();
        public bool GetSpawnHorses(BattleSideEnum side) => false;
        public int GetNumberOfPlayerControllableTroops() => 0;
    }

    /// <summary>Supplier stand-in with a directly settable removed count, for pinning the native formula.</summary>
    internal sealed class StubTroopSupplier : IMissionTroopSupplier
    {
        public int RemovedTroops;

        public int NumRemovedTroops => RemovedTroops;
        public int NumTroopsNotSupplied => 0;
        public bool AnyTroopRemainsToBeSupplied => false;
        public IEnumerable<IAgentOriginBase> SupplyTroops(int numberToAllocate) => Array.Empty<IAgentOriginBase>();
        public IAgentOriginBase SupplyOneTroop() => null!;
        public IEnumerable<IAgentOriginBase> GetAllTroops() => Array.Empty<IAgentOriginBase>();
        public BasicCharacterObject GetGeneralCharacter() => null!;
        public int GetNumberOfPlayerControllableTroops() => 0;
    }
}

/// <summary>Pins the native per-side spawn context to the supplier removal count; no game instances needed.</summary>
public class MissionBattleSideSpawnContextContractTests
{
    /// <summary>
    /// Contract lock-in: the native engine reads casualties EXCLUSIVELY through
    /// <c>IMissionTroopSupplier.NumRemovedTroops</c> — <c>NumberOfActiveTroops = _numSpawnedTroops -
    /// supplier.NumRemovedTroops</c>. Pins the feedback contract the whole BR-073 fix relies on, so a game
    /// update that changes it fails loudly here instead of silently re-stalling reinforcements.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-073")]
    public void NativeContract_NumberOfActiveTroops_ReadsSupplierNumRemovedTroops()
    {
        var supplier = new BattleReinforcementCasualtyQuotaTests.StubTroopSupplier();
        var context = new MissionBattleSideSpawnContext(
            new BattleReinforcementCasualtyQuotaTests.StubBattleSpawnLogic(MissionSpawnSettings.CreateDefaultSpawnSettings()),
            BattleSideEnum.Defender, supplier, isPlayerSide: true);
        context._numSpawnedTroops = 600;

        Assert.Equal(600, context.NumberOfActiveTroops);

        supplier.RemovedTroops = 250;
        Assert.Equal(350, context.NumberOfActiveTroops);
    }
}
