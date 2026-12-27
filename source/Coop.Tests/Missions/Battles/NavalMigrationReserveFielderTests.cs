using GameInterface.Services.MapEvents.TroopSupply;
using Common.Util;
using Coop.Tests.Server.Services.MobileParties;
using HarmonyLib;
using Missions.Battles;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

[Collection(nameof(CampaignCurrentCollection))]
public class NavalMigrationReserveFielderTests
{
    private const string Host = "host";
    private const string Pirates = "MapEventParty_pirates";
    private const string Raiders = "MapEventParty_raiders";

    [Fact]
    public void Tick_OnANonHost_TakesNoReserve()
    {
        var harness = new Harness(isHost: false);
        harness.AddAiHull(Pirates);
        harness.Recover(Origin(Pirates));

        harness.Fielder.Tick();

        harness.Reinforcements.Verify(r => r.GetRecoveryReserve(It.IsAny<BattleSideEnum>()), Times.Never);
    }

    [Fact]
    public void Tick_QueuesEachHullsOwnPartyFirst_ThenAnyParty_AndKeepsWhatDoesNotFit()
    {
        var harness = new Harness(isHost: true);
        var pirateHull = harness.AddAiHull(Pirates, capacity: 3);
        var raiderHull = harness.AddAiHull(Raiders, capacity: 4);
        harness.Recover(Origin(Pirates), Origin(Pirates), Origin(Raiders), Origin(Pirates), Origin(Pirates), Origin(Raiders),
            Origin(Pirates), Origin(Pirates));

        harness.Fielder.Tick();

        Assert.Equal(new[] { Pirates, Pirates, Pirates }, harness.Queued[pirateHull].Select(origin => origin.MapEventPartyId));
        Assert.Equal(new[] { Raiders, Raiders, Pirates, Pirates }, harness.Queued[raiderHull].Select(origin => origin.MapEventPartyId));
        Assert.Equal(1, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
        harness.Reinforcements.Verify(r => r.CompleteRecovery(It.IsAny<CoopAgentOrigin>()), Times.Exactly(7));

        harness.Capacity[pirateHull] = 4;
        harness.Fielder.Tick();

        Assert.Equal(4, harness.Queued[pirateHull].Count);
        Assert.Equal(0, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
    }

    [Fact]
    public void Tick_MarksRecoveredCrewIndependentBeforeQueueingItOnAnAiHull()
    {
        using var campaignScope = new MainPartyCampaignScope();
        var army = ObjectHelper.SkipConstructor<Army>();
        army.LeaderParty = campaignScope.MainParty;
        campaignScope.MainParty._army = army;
        var harness = new Harness(isHost: true);
        var hull = harness.AddAiHull(Pirates);
        var origin = new CoopAgentOrigin(new CharacterObject(), campaignScope.Party, 0, null, new UniqueTroopDescriptor(1), Pirates);
        Assert.True(origin.IsUnderPlayersCommand);
        Assert.True(origin.IsInSameArmyAsPlayer);
        harness.Recover(origin);

        harness.Fielder.Tick();

        Assert.False(origin.IsUnderPlayersCommand);
        Assert.False(origin.IsInSameArmyAsPlayer);
        Assert.Same(origin, Assert.Single(harness.Queued[hull]));
    }

    [Fact]
    public void Tick_WaitsForAHullStillBeingReplaced_ButCountsItsReserveAsPending()
    {
        var harness = new Harness(isHost: true);
        var hull = harness.AddAiHull(Pirates);
        var shipId = harness.Registry.Ships.Single().ShipId;
        harness.Replacing.Add(shipId);
        harness.Recover(Origin(Pirates), Origin(Pirates));

        harness.Fielder.Tick();

        Assert.Empty(harness.Queued[hull]);
        Assert.Equal(2, harness.Fielder.PendingReserve(BattleSideEnum.Defender));

        harness.Replacing.Remove(shipId);
        harness.Fielder.Tick();

        Assert.Equal(2, harness.Queued[hull].Count);
    }

    // M7: a troop a late replay brings in while it waits on a replacing hull is neither offered to the hull nor counted.
    [Fact]
    public void Tick_DropsAPendingTroopALateReplayBroughtInWhileItWaited()
    {
        var harness = new Harness(isHost: true);
        var hull = harness.AddAiHull(Pirates);
        var shipId = harness.Registry.Ships.Single().ShipId;
        harness.Replacing.Add(shipId);
        var replayed = Origin(Pirates);
        var waiting = Origin(Pirates);
        harness.Recover(replayed, waiting);
        harness.Fielder.Tick();

        harness.LateReplayed.Add(replayed);
        harness.Fielder.Tick();

        Assert.Equal(1, harness.Fielder.PendingReserve(BattleSideEnum.Defender));

        harness.Replacing.Remove(shipId);
        harness.Fielder.Tick();

        Assert.Equal(new[] { waiting }, harness.Queued[hull]);
        Assert.Equal(0, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
    }

    [Fact]
    public void PendingReserve_DropsReturnedCrewBeforeTheNextTick()
    {
        var harness = new Harness(isHost: true);
        var hull = harness.AddAiHull(Pirates, capacity: 0);
        harness.Recover(Origin(Pirates));
        harness.Fielder.Tick();
        Assert.Equal(1, harness.Fielder.PendingReserve(BattleSideEnum.Defender));

        harness.ReturnParty(Pirates);

        Assert.Equal(0, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
        harness.Capacity[hull] = 1;
        harness.Fielder.Tick();
        Assert.Empty(harness.Queued[hull]);
    }

    [Fact]
    public void PendingReserve_StopsCountingOnceNoAfloatAiHullCanTakeIt()
    {
        var harness = new Harness(isHost: true);
        var hull = harness.AddAiHull(Pirates, capacity: 0);
        harness.Recover(Origin(Pirates), Origin(Pirates));
        harness.Fielder.Tick();
        Assert.Equal(2, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
        Assert.Equal(0, harness.Fielder.PendingReserve(BattleSideEnum.Attacker));

        harness.Sinking.Add(hull);

        Assert.Equal(0, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
    }

    [Fact]
    public void Tick_LeavesThePlayersHullsAndAnotherSidesReserveAlone()
    {
        var harness = new Harness(isHost: true);
        var hull = harness.AddAiHull(Pirates);
        harness.Registry.TryRegister(new NetworkShipInfo(Guid.NewGuid(), Host, "MapEventParty_host", false,
            ShipTestHulls.Create(), null));
        harness.Recover(Origin(Pirates));
        // The attacker has reserve, so only having no afloat attacker AI hull keeps it from being taken.
        harness.Reinforcements.Setup(r => r.RecoveryReserveCount(BattleSideEnum.Attacker)).Returns(1);

        harness.Fielder.Tick();

        harness.Reinforcements.Verify(r => r.GetRecoveryReserve(BattleSideEnum.Defender), Times.Once);
        harness.Reinforcements.Verify(r => r.GetRecoveryReserve(BattleSideEnum.Attacker), Times.Never);
        Assert.Single(harness.Queued);
    }

    // D4: only AI hulls follow the host, so a player's own hull it simulates takes none of the recovered AI reserve.
    [Fact]
    public void Tick_QueuesOnlyOnAiHulls_NeverOnAPlayersOwnHull()
    {
        var harness = new Harness(isHost: true);
        var pirateHull = harness.AddAiHull(Pirates, capacity: 1);
        var playerHull = harness.AddPlayerHull("MapEventParty_player");
        harness.Recover(Origin(Pirates), Origin(Pirates));

        harness.Fielder.Tick();

        Assert.Equal(new[] { Pirates }, harness.Queued[pirateHull].Select(origin => origin.MapEventPartyId));
        Assert.Empty(harness.Queued[playerHull]);
        Assert.Equal(1, harness.Fielder.PendingReserve(BattleSideEnum.Defender));
    }

    // A recovered origin carries only the party it was supplied under for this decision.
    private static CoopAgentOrigin Origin(string mapEventPartyId)
    {
        var origin = (CoopAgentOrigin)RuntimeHelpers.GetUninitializedObject(typeof(CoopAgentOrigin));
        AccessTools.Field(typeof(CoopAgentOrigin), "<MapEventPartyId>k__BackingField").SetValue(origin, mapEventPartyId);
        return origin;
    }

    private sealed class Harness
    {
        private readonly List<CoopAgentOrigin> recovered = new();

        public Harness(bool isHost)
        {
            var session = new Mock<IBattleSession>();
            session.SetupGet(s => s.IsLocalHost).Returns(isHost);
            session.Setup(s => s.IsOwn(It.IsAny<string>())).Returns((string id) => id == Host);

            Reinforcements.Setup(r => r.GetRecoveryReserve(BattleSideEnum.Defender)).Returns(() =>
            {
                recovered.RemoveAll(LateReplayed.Contains);
                return recovered.ToList();
            });
            Reinforcements.Setup(r => r.RecoveryReserveCount(BattleSideEnum.Defender)).Returns(() => recovered.Count);
            Reinforcements.Setup(r => r.CompleteRecovery(It.IsAny<CoopAgentOrigin>()))
                .Callback((CoopAgentOrigin origin) => recovered.Remove(origin));

            var engine = new Mock<INavalShipEngine>();
            engine.Setup(e => e.SideOf(It.IsAny<MissionObject>())).Returns((MissionObject hull) =>
                Queued.ContainsKey(hull) ? BattleSideEnum.Defender : BattleSideEnum.Attacker);
            engine.Setup(e => e.IsSinking(It.IsAny<MissionObject>())).Returns((MissionObject hull) => Sinking.Contains(hull));
            engine.Setup(e => e.AddHullReserve(It.IsAny<MissionObject>(), It.IsAny<IReadOnlyList<IAgentOriginBase>>()))
                .Returns((MissionObject hull, IReadOnlyList<IAgentOriginBase> origins) =>
                {
                    int taken = Math.Min(origins.Count, Math.Max(0, Capacity[hull] - Queued[hull].Count));
                    Queued[hull].AddRange(origins.Take(taken).Cast<CoopAgentOrigin>());
                    return taken;
                });

            var hullAuthority = new Mock<INavalHullAuthority>();
            hullAuthority.Setup(a => a.IsReplacing(It.IsAny<Guid>())).Returns((Guid shipId) => Replacing.Contains(shipId));

            Fielder = new NavalMigrationReserveFielder(session.Object, Reinforcements.Object, Registry, engine.Object, hullAuthority.Object);
        }

        public Mock<IReinforcementFielder> Reinforcements { get; } = new();
        public NetworkShipRegistry Registry { get; } = new();
        public Dictionary<MissionObject, List<CoopAgentOrigin>> Queued { get; } = new();
        public Dictionary<MissionObject, int> Capacity { get; } = new();
        public HashSet<MissionObject> Sinking { get; } = new();
        public HashSet<Guid> Replacing { get; } = new();
        public HashSet<CoopAgentOrigin> LateReplayed { get; } = new();
        public NavalMigrationReserveFielder Fielder { get; }

        /// <summary>A Defender AI hull this host simulates.</summary>
        public MissionObject AddAiHull(string mapEventPartyId, int capacity = 40) => AddHull(mapEventPartyId, capacity, isNpcParty: true);

        /// <summary>A Defender hull of the host's own player party.</summary>
        public MissionObject AddPlayerHull(string mapEventPartyId) => AddHull(mapEventPartyId, 40, isNpcParty: false);

        // Registers a Defender hull this host simulates, with room for capacity queued troops.
        private MissionObject AddHull(string mapEventPartyId, int capacity, bool isNpcParty)
        {
            var hull = ShipTestHulls.Create();
            Queued[hull] = new List<CoopAgentOrigin>();
            Capacity[hull] = capacity;
            Assert.True(Registry.TryRegister(new NetworkShipInfo(Guid.NewGuid(), Host, mapEventPartyId, isNpcParty, hull, null)));
            return hull;
        }

        public void Recover(params CoopAgentOrigin[] origins) => recovered.AddRange(origins);
        public void ReturnParty(string partyId) => recovered.RemoveAll(origin => origin.MapEventPartyId == partyId);
    }
}
