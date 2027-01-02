using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using Moq;
using Missions;
using Missions.Agents.Extensions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>A leader or captain leaves and returns. Every peer must then hold the same battle.</summary>
public class ArmyRejoinMatrixTests : MissionTestEnvironment
{
    private const int A = 0;
    private const int Enemy = 1;
    private const int B = 2;
    private const int C = 3;
    private const int PartyTroops = 2;
    private const FormationClass GeneralsFormation = FormationClass.NumberOfRegularFormations;

    public enum Stage { BeforeReady, AfterReady, AfterTransfer }

    private static readonly string[] Ids = { "A", "enemy", "B", "C" };
    private static readonly int[] Members = { A, B, C };
    private readonly EnvironmentInstance[] clients;
    private readonly MockMission[] missions = new MockMission[4];
    private readonly CoopBattleController[] battles = new CoopBattleController[4];
    private readonly CoopTroopSupplier[] suppliers = new CoopTroopSupplier[4];
    private readonly HashSet<int> away = new();
    private string battleId = null!;
    private string[] heroes = null!;
    private string[] mobileParties = null!;
    private string troopId = null!;
    private string lordParty = null!;
    private string[] parties = null!;
    private BattleArmy army = null!;
    private BattleHostAssignment roles = null!;

    public ArmyRejoinMatrixTests(ITestOutputHelper output) : base(output, numClients: 4) => clients = Clients.ToArray();

    public static TheoryData<int, bool, Stage, string> Cases()
    {
        var cases = new TheoryData<int, bool, Stage, string>();
        foreach (int leaver in new[] { A, C })
            foreach (bool connectionLost in new[] { false, true })
                foreach (var stage in Enum.GetValues<Stage>())
                    foreach (string host in new[] { "B", "enemy", Ids[leaver] })
                        cases.Add(leaver, connectionLost, stage, host);
        return cases;
    }

    // Slot 0 has no captain, so leader A commands it. C captains slot 1. Every party has a horseman in both.
    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryPeerHoldsTheSameBattleAfterAReturn(int leaver, bool connectionLost, Stage stage, string host)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, host);
        if (stage != Stage.BeforeReady) StartBattle();
        if (stage == Stage.AfterTransfer)
        {
            // Each side gives the other one of its four soldiers.
            clients[A].Call(() => battles[A].ArmyPlans.RequestTransfer(new[] { 0 }, destination: 1, count: 1));
            clients[C].Call(() => battles[C].ArmyPlans.RequestTransfer(new[] { 1 }, destination: 0, count: 1));
            PumpAll();
            Assert.Equal(2, battles[B].ArmyDeployment.LocalPlan.Transfers.Length);
        }

        Leave(leaver, connectionLost);
        // Before Ready an outside player knows nothing about the army.
        var staying = Others(leaver).Where(i => i != Enemy || stage != Stage.BeforeReady).ToArray();
        var held = AssertEqualRosters(staying);
        Assert.DoesNotContain(held, info => info.CurrentAuthority == Ids[leaver]);
        // Before Ready every owner holds its own troops, so only the leaver's can be with an outside host.
        if (leaver == A) Assert.All(held.Where(info => PartyOf(info) == lordParty), info =>
            Assert.Contains(info.CurrentAuthority, stage == Stage.BeforeReady ? new[] { roles.HostControllerId } : new[] { roles.HostControllerId, "C" }));

        Return(fixture, leaver, connectionLost);
        if (stage == Stage.BeforeReady)
        {
            // Nobody edits the layout, yet every member already sees the same split.
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (int i in Members) Tick(i);
                PumpAll();
            }
            AssertEvenSplit(AssertEqualRosters(Members));
            StartBattle();
        }
        else Commit(leaver);
        PumpAll();

        AssertSameBattle();
        if (stage != Stage.AfterTransfer) AssertEvenSplit(AssertEqualRosters(Members));
    }

    [Theory]
    [InlineData(A, false, true)]
    [InlineData(A, true, true)]
    [InlineData(C, false, true)]
    [InlineData(C, true, true)]
    [InlineData(A, false, false)]
    [InlineData(A, true, false)]
    [InlineData(C, false, false)]
    [InlineData(C, true, false)]
    public void EveryPeerHoldsTheSameBattleAfterLeaderAndCaptainWereBothGone(int firstBack, bool connectionLost, bool afterReady)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        if (afterReady) StartBattle();

        Leave(A, connectionLost);
        Leave(C, connectionLost);
        foreach (int i in new[] { firstBack, firstBack == A ? C : A })
        {
            Return(fixture, i, connectionLost);
            if (afterReady) Commit(i);
            PumpAll();
        }
        if (!afterReady) StartBattle();

        AssertSameBattle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPeerHoldsTheSameBattleWhenTheHostStartsForAnAbsentLeader(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        Leave(A, connectionLost: true);
        Leave(C, connectionLost);
        Return(fixture, C, connectionLost);
        PumpAll();

        clients[B].Call(battles[B].ArmyDeployment.RequestReady);
        PumpAll();
        foreach (int i in new[] { B, C }) Commit(i);
        PumpAll();

        var agents = AssertEqualRosters(new[] { B, C, Enemy });
        Assert.All(agents.Where(info => !info.Agent.IsMount), info =>
            Assert.Equal(info.Agent.Formation.FormationIndex == FormationClass.Infantry ? "B" : "C", info.CurrentAuthority));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFallenCaptainReturnsWithoutItsCommandOnEveryPeer(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        StartBattle();
        // These parties have no player hero, so record the fall that its removal reports.
        foreach (int i in new[] { A, B, C, Enemy })
            clients[i].Call(() =>
            {
                var members = (IArmyMembers)AccessTools.Field(typeof(CoopBattleController), "members").GetValue(battles[i]);
                Assert.True(members.RecordFallen("C"));
                battles[i].ArmyCombat.RefreshLiveAuthority();
            });
        PumpAll();

        Leave(C, connectionLost);
        Return(fixture, C, connectionLost);
        Commit(C);
        PumpAll();

        foreach (int i in Members) Assert.Null(battles[i].ArmyCombat.Command.Commander(1));
        var agents = AssertEqualRosters(new[] { A, B, C, Enemy });
        Assert.All(agents.Where(info => !info.Agent.IsMount), info =>
            Assert.Equal(info.Agent.Formation.FormationIndex == FormationClass.Infantry ? "A" : "B", info.CurrentAuthority));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPeerHoldsTheSameBattleAfterTheWholeArmyLeavesAndReturns(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "enemy");
        StartBattle();

        foreach (int i in Members) Leave(i, connectionLost);
        foreach (int i in new[] { C, A, B })
        {
            Return(fixture, i, connectionLost);
            Commit(i);
            PumpAll();
        }

        AssertSameBattle();
    }

    // An outside host never sees the private copies, so they are gone once the last member leaves.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeArmyGetsItsSoldiersBackWhenEveryPrivateCopyWasLostBeforeReady(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "enemy");

        foreach (int i in Members) Leave(i, connectionLost);
        foreach (int i in new[] { C, A, B })
        {
            Return(fixture, i, connectionLost);
            PumpAll();
        }
        // B's copies are held by the others this time, so they must not be fielded twice.
        Leave(B, connectionLost: true);
        Return(fixture, B, connectionLost: true);
        PumpAll();
        StartBattle();

        var riders = AssertEqualRosters(new[] { A, B, C, Enemy }).Where(info => !info.Agent.IsMount).ToArray();
        Assert.Equal(4 * PartyTroops, riders.Length);
        Assert.Equal(riders.Length, riders.Select(info => (CoopAgentOrigin)info.Agent.Origin)
            .Select(origin => (origin.MapEventPartyId, origin.UniqueSeed)).Distinct().Count());
        Assert.All(riders, info =>
            Assert.Equal(battles[A].ArmyCombat.Command.Commander((int)info.Agent.Formation.FormationIndex), info.CurrentAuthority));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void ReturningLeaderTakesBackItsTroopsAfterTheOutsideHostHoldingThemLeft(bool connectionLost, bool afterReady)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "enemy");
        if (afterReady) StartBattle();

        Leave(A, connectionLost);
        Leave(Enemy, connectionLost);
        Assert.DoesNotContain(AssertEqualRosters(new[] { B, C }), info => info.CurrentAuthority is "A" or "enemy");
        Return(fixture, A, connectionLost);
        if (afterReady) Commit(A);
        else StartBattle();
        PumpAll();

        AssertSameBattle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPeerHoldsTheSameBattleWhenATransferReachesTheLeaderAfterItsSenderLeft(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        StartBattle();
        var host = clients[B].Resolve<MockBattleNetwork>();
        host.RouteMessages = false;
        clients[C].Call(() => battles[C].ArmyPlans.RequestTransfer(new[] { 1 }, destination: 0, count: 2));
        var decision = host.NetworkSentMessages.GetMessages<NetworkArmyPlan>().Last();
        Assert.Equal(2, decision.Transfers.Length);
        host.RouteMessages = true;

        Leave(C, connectionLost);
        clients[B].Call(() => host.Send("A", decision));
        clients[B].Call(() => host.Send("enemy", decision));
        PumpAll();
        AssertEqualRosters(new[] { A, B, Enemy });
        Return(fixture, C, connectionLost);
        Commit(C);
        PumpAll();

        AssertSameBattle();
    }

    [Fact]
    public void ReturnedCaptainsLaterWaveFollowsTheLeadersSplitToo()
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        StartBattle();
        Leave(C, connectionLost: false);
        Return(fixture, C, connectionLost: false, laterTroops: 2);
        Commit(C);
        PumpAll();

        clients[C].Call(() => FieldArmyWave(clients[C], missions[C], suppliers[C], count: 2));
        Tick(C);
        PumpAll();

        var own = AssertEqualRosters(new[] { A, B, C, Enemy }).Where(info => !info.Agent.IsMount && PartyOf(info) == parties[C]);
        Assert.Equal(new[] { FormationClass.Infantry, FormationClass.Infantry, FormationClass.Ranged, FormationClass.Ranged },
            own.Select(info => info.Agent.Formation.FormationIndex).OrderBy(slot => slot));
    }

    [Fact]
    public void ReturnedCaptainsHeroStaysOutOfTheSplitAndUnderItsPlayer()
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        StartBattle();
        Leave(C, connectionLost: false);
        var characterId = CreateHeroCharacter(C);
        Return(fixture, C, connectionLost: false, heroCharacter: characterId);
        Commit(C);
        PumpAll();

        var agents = AssertEqualRosters(new[] { A, B, C, Enemy });
        var captain = Assert.Single(agents, info => info.Agent.Character?.IsHero == true);
        Assert.Equal("C", captain.CurrentAuthority);
        Assert.Equal(GeneralsFormation, captain.Agent.Formation.FormationIndex);
        AssertEvenSplit(agents.Where(info => info != captain).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    // Vanilla's Start Battle gives Player control to InitialPlayerAgent, so the army path must not replace the hero before it.
    public void StayingPlayersKeepControlOfTheirHeroesWhenTheHostingLeaderReturnsBeforeReady(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        EnterBattle(fixture, "A");
        var characters = new Dictionary<int, string> { [B] = CreateHeroCharacter(B), [C] = CreateHeroCharacter(C) };
        foreach (int i in Members) missions[i].TrackInitialPlayerAgent = true;
        foreach (int i in Members) Field(i, supplied: 0, lordSupplied: 0, heroCharacter: characters.GetValueOrDefault(i));
        Agent[] own = new Agent[Ids.Length];
        foreach (int i in new[] { B, C })
            clients[i].Call(() =>
            {
                own[i] = PartyHero(i);
                Mission.Current._initialPlayerAgent = own[i];
            });
        foreach (int i in Members) OpenLayout(i);
        PumpAll();
        Leave(A, connectionLost);
        PumpAll();
        Return(fixture, A, connectionLost);
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (int i in Members) Tick(i);
            PumpAll();
        }
        // Stands in for vanilla's Start Battle handback, which the mesh's Commit does not run.
        foreach (int i in new[] { B, C })
            clients[i].Call(() =>
            {
                Assert.True(own[i].IsLive());
                Assert.Same(own[i], PartyHero(i));
                own[i].Controller = AgentControllerType.Player;
                Mission.Current.MainAgent = own[i];
            });
        StartBattle();
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (int i in Members) Tick(i);
            PumpAll();
        }
        foreach (int i in new[] { B, C })
            clients[i].Call(() =>
            {
                Assert.Equal((Ids[i], AgentControllerType.Player), (Ids[i], own[i].Controller));
                Assert.Same(own[i], Mission.Current.MainAgent);
                Assert.Same(own[i], Mission.Current.InitialPlayerAgent);
            });
    }

    public enum Seats { CaptainAndTwoSupporters, TwoSupporters, SupporterUnderNpcCaptain, Unseated, TwoSlots }

    public enum Drop { None, LeaderBeforeReady, SupporterRejoinsAfterStartKeepsItsPlace }

    public static TheoryData<Seats, Drop> SeatCases()
    {
        var cases = new TheoryData<Seats, Drop>();
        foreach (var seats in Enum.GetValues<Seats>())
            foreach (var drop in new[] { Drop.None, Drop.LeaderBeforeReady })
                cases.Add(seats, drop);
        cases.Add(Seats.CaptainAndTwoSupporters, Drop.SupporterRejoinsAfterStartKeepsItsPlace);
        return cases;
    }

    // Every client puts its own hero on the same local formation spot, so shared formations started with heroes inside each other.
    [Theory]
    [MemberData(nameof(SeatCases))]
    public void OnlyTheFirstPlayerHeroOfAFormationKeepsItsPlaceAndAllStartBattleApart(Seats seats, Drop drop)
    {
        using var fixture = new MissionEngineFixture();
        EnterBattle(fixture, "A");
        var characters = Members.ToDictionary(i => i, CreateHeroCharacter);
        foreach (int i in Members) Field(i, supplied: 0, lordSupplied: 0, heroCharacter: characters[i]);
        // The leader gives slot 1 troops, so its claims survive the layout a returning leader rebuilds.
        if (seats == Seats.TwoSlots)
            foreach (var agent in missions[A].Agents.Where(agent => agent.Origin is CoopAgentOrigin { UniqueSeed: 17 }))
                agent.Formation = missions[A].PlayerTeam.GetFormation((FormationClass)1).Shell;
        foreach (int i in Members) OpenLayout(i);
        var npcCaptain = seats == Seats.SupporterUnderNpcCaptain ? Guid.NewGuid() : Guid.Empty;
        BindPlacedLayout(npcCaptain);
        PumpAll();
        var claims = seats switch
        {
            // A supporter claims before the captain, who still keeps its place.
            Seats.CaptainAndTwoSupporters => new (int Member, int Slot, bool Captain)[] { (B, 0, false), (A, 0, true), (C, 0, false) },
            Seats.TwoSupporters => new (int Member, int Slot, bool Captain)[] { (B, 0, false), (C, 0, false) },
            Seats.SupporterUnderNpcCaptain => new (int Member, int Slot, bool Captain)[] { (B, 0, false) },
            // Each formation lines up its own heroes only.
            Seats.TwoSlots => new (int Member, int Slot, bool Captain)[] { (A, 0, true), (B, 1, false), (C, 1, false) },
            _ => Array.Empty<(int Member, int Slot, bool Captain)>(),
        };
        // The player captain, else the first supporter, else the first unseated hero keeps its place. An NPC captain keeps slot 0's.
        var stayers = seats switch
        {
            Seats.TwoSupporters or Seats.TwoSlots => new[] { A, B },
            _ => new[] { A },
        };
        foreach (var (i, slot, captain) in claims)
        {
            Guid heroAgent = Guid.Empty;
            clients[i].Call(() =>
            {
                Assert.True(clients[i].Resolve<INetworkAgentRegistry>().TryGetAgentInfo(PartyHero(i), out var info));
                heroAgent = info.AgentId;
            });
            var request = new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim(Ids[i], heroAgent, slot, generation: 0, captain));
            clients[i].Call(() =>
            {
                if (i == A) clients[i].Resolve<IMessageBroker>().Publish(this, request);
                else clients[i].Resolve<MockBattleNetwork>().Send("A", request);
            });
            PumpAll();
        }
        Assert.Equal(claims.Length, battles[B].ArmyDeployment.LocalPlan.Claims?.Length ?? 0);
        if (drop == Drop.LeaderBeforeReady)
        {
            Leave(A, connectionLost: false);
            PumpAll();
            Return(fixture, A, connectionLost: false, heroCharacter: characters[A]);
            BindPlacedLayout(npcCaptain);
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (int i in Members) Tick(i);
                PumpAll();
            }
        }
        // Each client puts its own hero on the front-middle spot of its formation, the generals' behind the army.
        // Unseated movers line up ahead of slot 0.
        var seat = claims.ToDictionary(claim => claim.Member, claim => claim.Slot);
        var anchor = Members.ToDictionary(i => i, i => SlotAnchor(seat.TryGetValue(i, out int slot) ? slot : 0));
        var own = new Dictionary<int, Agent>();
        foreach (int i in Members)
            clients[i].Call(() =>
            {
                own[i] = PartyHero(i);
                own[i].TeleportToPosition(seat.ContainsKey(i) ? anchor[i].ToVec3() : new Vec3(0f, -20f, 0f));
                own[i].Controller = AgentControllerType.Player;
                Mission.Current.MainAgent = own[i];
            });
        StartBattle();
        var before = Members.ToDictionary(i => i, i => own[i].Position.AsVec2);
        foreach (int i in Members) clients[i].Call(battles[i].OnAfterDeploymentFinished);

        foreach (int i in Members)
            Assert.Equal((Ids[i], stayers.Contains(i)), (Ids[i], own[i].Position.AsVec2.Distance(before[i]) < 0.01f));
        if (npcCaptain != Guid.Empty)
            Assert.All(Members, i => Assert.True(own[i].Position.AsVec2.Distance(Vec2.Zero) >= 2f, $"{Ids[i]} is on the NPC captain's spot"));
        // Movers line up in front of the front rank, which both slots hold on y = 0 facing +y, never among the soldiers.
        Assert.All(Members.Where(i => !stayers.Contains(i)), i => Assert.True(own[i].Position.y >= 3f, $"{Ids[i]} moved behind the front rank"));
        Assert.All(Members.Where(i => !stayers.Contains(i)), i => Assert.True(own[i].Position.AsVec2.Distance(anchor[i]) <= 10f, $"{Ids[i]} left its formation's line"));

        // Each hero is simulated by its owner, so its owner's placement is what every peer sees.
        foreach (int i in Members)
            foreach (int j in Members.Where(j => j > i))
                Assert.True(own[i].Position.AsVec2.Distance(own[j].Position.AsVec2) >= 2f,
                    $"{Ids[i]} and {Ids[j]} start {own[i].Position.AsVec2.Distance(own[j].Position.AsVec2):0.00} m apart");
        // Every peer derives the same spots from its frozen plan.
        var spots = Members.Select(i =>
        {
            var controllers = battles[i].ArmyDeployment.Army.Controllers;
            return string.Join("|", controllers.Select(id => ArmyHeroSpacing.Spot(battles[i].ArmyDeployment.LocalPlan, controllers, id)
                is { } spot ? $"{spot.Formation.Slot}:{spot.Index}" : "stays"));
        }).ToArray();
        Assert.All(spots, spot => Assert.Equal(spots[0], spot));

        if (drop != Drop.SupporterRejoinsAfterStartKeepsItsPlace) return;
        // A supporter rejoining the live battle keeps its hero where it stands, never back at the deployment line.
        Leave(C, connectionLost: false);
        PumpAll();
        Return(fixture, C, connectionLost: false, heroCharacter: characters[C]);
        Commit(C);
        PumpAll();
        var standing = new Vec3(50f, 50f, 0f);
        Agent rejoined = null!;
        clients[C].Call(() =>
        {
            rejoined = PartyHero(C);
            rejoined.TeleportToPosition(standing);
            rejoined.Controller = AgentControllerType.Player;
            Mission.Current.MainAgent = rejoined;
            battles[C].OnAfterDeploymentFinished();
        });
        Assert.Equal(standing.AsVec2, rejoined.Position.AsVec2);
    }

    // Each slot's front middle: side by side, 20 m apart on y = 0, all facing +y.
    private static Vec2 SlotAnchor(int slot) => new(20f * slot, 0f);

    // The leader's Order of Battle places both slots side by side, as the native view captures them.
    private void BindPlacedLayout(Guid npcCaptain)
    {
        var view = new Mock<IArmyDeploymentView>();
        view.SetupGet(v => v.SlotCount).Returns(2);
        view.Setup(v => v.Capture(It.IsAny<int>(), It.IsAny<Guid[]>(), It.IsAny<int>()))
            .Returns((int slot, Guid[] agents, int generation) => new ArmyFormation(slot, agents, DeploymentFormationClass.Infantry,
                generation, Array.Empty<FormationFilterType>(), slot == 0 ? npcCaptain : Guid.Empty, Array.Empty<Guid>(),
                SlotAnchor(slot), new Vec2(0f, 1f), 10f,
                ArrangementOrder.ArrangementOrderEnum.Line));
        clients[A].Call(() =>
        {
            var leader = battles[A].ArmyDeployment;
            leader.Bind(view.Object);
            leader.LayoutChanged();
            leader.Flush(0);
        });
    }

    [Theory]
    [InlineData("enemy", false)]
    [InlineData("enemy", true)]
    [InlineData("C", false)]
    public void ReturningLeaderGetsItsLordTroopsWhileAnotherMemberIsStillLoading(string host, bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        EnterBattle(fixture, host);
        Field(A, supplied: 0, lordSupplied: 0);
        Field(C, supplied: 0, lordSupplied: 0);

        Leave(A, connectionLost);
        Return(fixture, A, connectionLost, openLayout: false);
        Field(B, supplied: 0, lordSupplied: 0);
        Tick(A);

        var returned = Roster(A).Select(info => info.AgentId).ToArray();
        Assert.Equal(2 * 4 * PartyTroops, returned.Length);
        Assert.Equal(Roster(C).Select(info => info.AgentId), returned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PeersAgreeWhenTheLeaderLeavesWhileTheFreezeIsInFlight(bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        var host = clients[B].Resolve<MockBattleNetwork>();
        host.RouteMessages = false;
        clients[A].Call(battles[A].ArmyDeployment.RequestReady);
        var frozen = host.NetworkSentMessages.GetMessages<NetworkArmyPlan>().Last(plan => plan.Phase == ArmyPlanPhase.Frozen);
        host.RouteMessages = true;

        // B froze before the leader left. C hears about the departure first.
        Leave(A, connectionLost);
        clients[B].Call(() => host.Send("C", frozen));
        PumpAll();

        Assert.True(battles[B].ArmyDeployment.IsActive);
        Assert.True(battles[C].ArmyDeployment.IsActive);
        foreach (var info in AssertEqualRosters(new[] { B, C }).Where(info => !info.Agent.IsMount))
            Assert.Equal(info.Agent.Formation.FormationIndex == FormationClass.Infantry ? "B" : "C", info.CurrentAuthority);
    }

    // The single hero agent of this member's party in its own mission.
    private Agent PartyHero(int i) => missions[i].Agents.Single(agent => agent.Character?.IsHero == true
        && agent.Origin is CoopAgentOrigin origin && origin.MapEventPartyId == parties[i]);

    // A hero character for this member's player, so its party's hero troop is a real hero.
    private string CreateHeroCharacter(int i)
    {
        var characterId = CreateRegisteredObject<CharacterObject>();
        foreach (var client in clients)
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[i], out var hero));
                character.HeroObject = hero;
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobileParties[i], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject(Ids[i]));
            });
        return characterId;
    }

    private void EnterBattle(MissionEngineFixture fixture, string host)
    {
        (battleId, mobileParties, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C", "lord");
        var keys = AttackerPartyIds(mobileParties[A], mobileParties[B], mobileParties[C], mobileParties[4]);
        parties = new[] { keys[0], "", keys[1], keys[2] };
        lordParty = keys[3];
        troopId = CreateRegisteredObject<CharacterObject>();
        army = new BattleArmy("A", new[] { "A", "B", "C" }, keys);
        roles = new BattleHostAssignment(host, Ids.Where(id => id != host).ToArray(), 1);
        for (int i = 0; i < clients.Length; i++)
        {
            suppliers[i] = CreateSupplier(i);
            Enter(fixture, i);
        }
    }

    private void OpenDeployment(MissionEngineFixture fixture, string host)
    {
        EnterBattle(fixture, host);
        foreach (int i in Members) Field(i, supplied: 0, lordSupplied: 0);
        // The leader splits each party over both slots before sharing its first layout.
        foreach (var agent in missions[A].Agents.Where(agent => agent.Origin is CoopAgentOrigin { UniqueSeed: 17 }))
            agent.Formation = missions[A].PlayerTeam.GetFormation((FormationClass)1).Shell;
        foreach (int i in Members) OpenLayout(i);
        var claim = new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true));
        clients[C].Call(() =>
        {
            if (host == "C") clients[C].Resolve<IMessageBroker>().Publish(this, claim);
            else clients[C].Resolve<MockBattleNetwork>().Send(host, claim);
        });
        PumpAll();
        Assert.Single(battles[A].ArmyDeployment.LocalPlan.Claims);
    }

    private void Enter(MissionEngineFixture fixture, int i) => clients[i].Call(() =>
    {
        (missions[i], battles[i]) = EnterArmyBattle(fixture, clients[i], battleId, new[] { army }, roles,
            i == Enemy ? BattleSideEnum.Defender : BattleSideEnum.Attacker);
        missions[i].SpawnMounted = true;
        BattleSpawnGate.BeginBattle(battleId);
        foreach (var id in Others(i).Select(other => Ids[other]))
            clients[i].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(id, battleId));
    });

    // Fields whatever the grant says this client has not supplied yet, in the slot numbered like the troop's class as
    // native spawning does. The leader also fields its lord's party.
    private void Field(int i, int supplied, int lordSupplied, Action? beforeFielding = null, int laterTroops = 0,
        string? heroCharacter = null) => clients[i].Call(() =>
    {
        var troops = Enumerable.Range(16, PartyTroops).Select(seed => new TroopReserveEntry(seed, troopId, 0)).ToArray();
        var own = troops.Concat(Enumerable.Range(18, laterTroops).Select(seed => new TroopReserveEntry(seed, troopId, 0)));
        if (heroCharacter != null) own = own.Prepend(new TroopReserveEntry(30, heroCharacter, 0));
        var grants = new List<PartyReserve> { new(parties[i], supplied, own.ToArray(), isReceiverPlayerParty: true) };
        if (i == A) grants.Add(new PartyReserve(lordParty, lordSupplied, troops));
        suppliers[i] = CreateSupplier(i);
        suppliers[i].SetReserve(grants.ToArray(), sideTotal: 8, playerOwnedParties: 3, authoritativeBattleSize: 1000);
        WithArmySupplier(battleId, suppliers[i], () => beforeFielding?.Invoke());
        FieldArmyWave(clients[i], missions[i], suppliers[i], suppliers[i].NumTroopsNotSupplied - laterTroops);
        // Native deployment moves every player hero to the generals' formation.
        foreach (var hero in missions[i].Agents.Where(agent => agent.Character?.IsHero == true))
            hero.Formation = missions[i].PlayerTeam.GetFormation(GeneralsFormation).Shell;
        Tick(i);
    });

    private CoopTroopSupplier CreateSupplier(int i) =>
        new(battleId, BattleSideEnum.Attacker, clients[i].ObjectManager, new BattleAgentBudget());

    private void Tick(int i) => clients[i].Call(() =>
        WithArmySupplier(battleId, suppliers[i], () => battles[i].OnMissionTick(0f)));

    private void OpenLayout(int i)
    {
        clients[i].Call(battles[i].ArmyDeployment.OpenLayout);
        Tick(i);
    }

    private void StartBattle()
    {
        clients[A].Call(() =>
        {
            battles[A].ArmyDeployment.Flush(0);
            battles[A].ArmyDeployment.RequestReady();
        });
        PumpAll();
        foreach (int i in Members) Commit(i);
        PumpAll();
    }

    // The native deployment controller reports this when its screen closes.
    private void Commit(int i)
    {
        WithArmySupplier(battleId, suppliers[i], () => clients[i].PumpGameThread());
        Assert.True(battles[i].ArmyDeployment.IsActive);
        clients[i].Call(battles[i].OnDeploymentFinished);
        Tick(i);
    }

    private void Leave(int leaver, bool connectionLost)
    {
        foreach (int i in Others(leaver))
        {
            clients[i].Call(() =>
            {
                var broker = clients[i].Resolve<IMessageBroker>();
                if (connectionLost) broker.Publish(this, new MissionPeerDisconnected(Ids[leaver], battleId));
                else broker.Publish(this, new MissionPeerLeft(Ids[leaver], battleId));
            });
            clients[i].PumpGameThread();
        }
        clients[leaver].Call(battles[leaver].OnEndMissionInternal);
        away.Add(leaver);
        if (roles.HostControllerId == Ids[leaver]) ElectNextHost();
        // Ending a mission clears the battle gate that every headless client shares.
        BattleSpawnGate.BeginBattle(battleId);
    }

    // The campaign server names the successor once it confirms the host's departure.
    private void ElectNextHost()
    {
        var present = new[] { B, A, C, Enemy }.Where(i => !away.Contains(i)).Select(i => Ids[i]).ToArray();
        roles = new BattleHostAssignment(present[0], present.Skip(1).ToArray(), roles.Epoch + 1);
        foreach (int i in Others(-1))
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleHostAssigned(battleId, roles.HostControllerId, roles.SuccessorControllerIds.ToArray(), roles.Epoch)));
        PumpAll();
    }

    private void Return(MissionEngineFixture fixture, int leaver, bool connectionLost, bool openLayout = true,
        int laterTroops = 0, string? heroCharacter = null)
    {
        away.Remove(leaver);
        Enter(fixture, leaver);
        var host = clients[Array.IndexOf(Ids, roles.HostControllerId)].Resolve<MockBattleNetwork>();
        int alreadySent = host.DirectMessageSends.Count;
        foreach (int i in Others(leaver))
            clients[i].Call(() => WithArmySupplier(battleId, suppliers[i], () =>
                clients[i].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(Ids[leaver], battleId))));
        // The campaign server forgets only a withdrawn player's own party. A lord's supply pointer stays where it was.
        // The mission registers its suppliers before the host's answer arrives, so apply that answer to them.
        var restore = host.DirectMessageSends.Skip(alreadySent).Where(send => send.ControllerId == Ids[leaver])
            .Select(send => send.Message).OfType<NetworkRestoreArmySupply>().ToArray();
        Field(leaver, supplied: connectionLost ? PartyTroops : 0, lordSupplied: PartyTroops, beforeFielding: () =>
        {
            foreach (var message in restore) clients[leaver].Resolve<IMessageBroker>().Publish(this, message);
        }, laterTroops, heroCharacter);
        if (openLayout) OpenLayout(leaver);
    }

    private IEnumerable<int> Others(int leaver) => new[] { A, B, C, Enemy }.Where(i => i != leaver && !away.Contains(i));

    private void PumpAll()
    {
        for (int pass = 0; pass < 3; pass++)
            foreach (var client in clients) client.PumpGameThread();
    }

    private void AssertSameBattle()
    {
        foreach (int i in Members)
        {
            Assert.Equal((Ids[i], "A"), (Ids[i], battles[i].ArmyCombat.Command.Commander(0)));
            Assert.Equal((Ids[i], "C"), (Ids[i], battles[i].ArmyCombat.Command.Commander(1)));
        }

        var agents = AssertEqualRosters(new[] { A, B, C, Enemy }.Except(away).ToArray());
        var riders = agents.Where(info => !info.Agent.IsMount).ToArray();
        Assert.Equal(4 * PartyTroops, riders.Length);
        Assert.Equal(2 * riders.Length, agents.Length);
        Assert.Equal(riders.Length, riders.Select(info => (CoopAgentOrigin)info.Agent.Origin)
            .Select(origin => (origin.MapEventPartyId, origin.UniqueSeed)).Distinct().Count());
        foreach (var rider in riders)
        {
            Assert.Equal(rider.Agent.Formation.FormationIndex == FormationClass.Infantry ? "A" : "C", rider.CurrentAuthority);
            Assert.True(clients[A].Resolve<INetworkAgentRegistry>().TryGetAgentInfo(rider.Agent.MountAgent, out var mount));
            Assert.Equal(rider.CurrentAuthority, mount.CurrentAuthority);
        }
    }

    // Every peer names the same simulator and revision for each agent, and only that simulator drives its copy.
    private CoopAgentInfo[] AssertEqualRosters(int[] peers)
    {
        var expected = Roster(peers[0]);
        foreach (int i in peers)
        {
            var roster = Roster(i);
            Assert.Equal(expected.Select(Describe), roster.Select(Describe));
            foreach (var info in roster.Where(info => !info.Agent.IsMount))
                Assert.Equal((Ids[i], info.AgentId, info.CurrentAuthority == Ids[i]),
                    (Ids[i], info.AgentId, info.Agent.Controller == AgentControllerType.AI));
        }
        return expected;

        static string Describe(CoopAgentInfo info) =>
            $"{info.AgentId} {info.CurrentAuthority}@{info.AuthorityRevision} slot {info.Agent.Formation?.FormationIndex}";
    }

    private CoopAgentInfo[] Roster(int i)
    {
        var registry = clients[i].Resolve<INetworkAgentRegistry>();
        return registry.GetControllerIds().SelectMany(registry.GetAgents).OrderBy(info => info.AgentId).ToArray();
    }

    private static string? PartyOf(CoopAgentInfo info) => (info.Agent.Origin as CoopAgentOrigin)?.MapEventPartyId;

    // The leader's split puts half of each party in either slot. New soldiers must follow it.
    private void AssertEvenSplit(CoopAgentInfo[] agents)
    {
        foreach (var party in agents.Where(info => !info.Agent.IsMount).GroupBy(PartyOf))
            Assert.Equal(new[] { FormationClass.Infantry, FormationClass.Ranged },
                party.Select(info => info.Agent.Formation.FormationIndex).OrderBy(slot => slot));
    }
}
