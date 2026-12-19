using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises mounted command, damage routing and ownership changes on mission agents.</summary>
public class ArmyCommandTests : MissionTestEnvironment
{
    private const int A = 0;
    private const int Enemy = 1;
    private const int B = 2;
    private const int C = 3;

    public ArmyCommandTests(ITestOutputHelper output) : base(output, numClients: 4) { }

    [Theory]
    [InlineData(1, 80f)]
    [InlineData(50, 100f)]
    public void ForwardedBlowAppliesOnceOnlyIfTheTransferArrivesBeforeTimeout(int ticksBeforePlan, float expectedHealth)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-B" });
        var attackerId = Guid.NewGuid();
        var victimId = Guid.NewGuid();
        var controllers = new CoopBattleController[clients.Length];
        var victims = new Agent[clients.Length];
        var attackers = new Agent[clients.Length];
        foreach (var i in new[] { Enemy, B, C })
        {
            var client = clients[i];
            client.Call(() =>
            {
                var (mock, controller) = EnterArmyBattle(fixture, client, battleId, new[] { army },
                    new BattleHostAssignment("A", new[] { "B", "C" }, 1));
                controllers[i] = controller;
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-B");
                victims[i] = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                    .Controller(i == B ? AgentControllerType.AI : AgentControllerType.None));
                attackers[i] = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.DefenderTeam.Shell)
                    .Controller(i == Enemy ? AgentControllerType.AI : AgentControllerType.None));
                var registry = client.Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryRegisterAgent("B", victimId, victims[i]));
                Assert.True(registry.TryRegisterAgent("enemy", attackerId, attackers[i]));
            });
        }
        var sender = clients[Enemy].Resolve<MockBattleNetwork>();
        sender.RouteMessages = false;
        clients[Enemy].Call(() =>
        {
            var blow = new Blow(attackers[Enemy].Index) { InflictedDamage = 20, DamageType = DamageTypes.Pierce };
            clients[Enemy].Resolve<IMessageBroker>().Publish(this, new BattlePuppetHit(victims[Enemy], attackers[Enemy], blow,
                new AttackCollisionData { InflictedDamage = 20 }));
            controllers[Enemy].OnPreDisplayMissionTick(0.1f);
        });
        var hit = Assert.Single(sender.NetworkSentMessages.GetMessages<NetworkApplyBattleDamage>());
        Assert.Equal(0, hit.VictimRevision);
        var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
        var plan = new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 4,
            new[] { new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true) },
            ArmyPlanPhase.Active, transfers: new[] { new ArmyTransfer(victimId, 1, ArmyCommand.AuthorityRevision(1, 4), Guid.Empty) });
        clients[B].Call(() => clients[B].Resolve<IMessageBroker>().Publish(this, plan));
        sender.RouteMessages = true;
        clients[Enemy].Call(() => sender.Send("B", hit));
        clients[B].Call(() => Assert.Equal(100f, victims[B].Health));
        clients[C].Call(() =>
        {
            // Let mission time advance on the recipient while the host decision is in flight.
            for (int tick = 0; tick < ticksBeforePlan; tick++)
                controllers[C].OnPreDisplayMissionTick(0.1f);
            Assert.Equal(100f, victims[C].Health);
            clients[C].Resolve<IMessageBroker>().Publish(this, plan);
            controllers[C].OnPreDisplayMissionTick(0.1f);
            controllers[C].OnPreDisplayMissionTick(0.1f);
            Assert.Equal(expectedHealth, victims[C].Health);
        });
    }

    public enum HorseArrival { Late, Removed }

    [Theory]
    [InlineData(HorseArrival.Late)]
    [InlineData(HorseArrival.Removed)]
    public void TransferWaitsForALateHorseButNeverForARemovedHorse(HorseArrival horseArrival)
    {
        WithAdoptedRider(scenario =>
        {
            var registry = scenario.Registry;
            var info = scenario.Rider;
            var rider = info.Agent;
            var mountId = Guid.NewGuid();
            rider.MountAgent = null;
            rider.IsRunningAway = true;
            var revision = ArmyCommand.AuthorityRevision(1, 2);
            var move = new ArmyTransfer(info.AgentId, 1, revision, mountId);
            if (horseArrival != HorseArrival.Late)
            {
                Assert.True(registry.TryRegisterAgent("A", mountId, scenario.Horse));
                Assert.True(registry.RemoveAgent(mountId));
            }

            scenario.BindActive(hostEpoch: 1, revision: 2, move);
            if (horseArrival == HorseArrival.Late)
            {
                Assert.Equal("A", info.CurrentAuthority);
                Assert.True(registry.TryRegisterAgent("A", mountId, scenario.Horse));
                Assert.True(registry.TryGetAgentInfo(mountId, out var lateMount));
                scenario.Command.ApplyPending(lateMount);
            }
            Assert.Equal(("C", revision), (info.CurrentAuthority, info.AuthorityRevision));
            Assert.Equal(1, (int)rider.Formation.FormationIndex);
            Assert.False(rider.IsRunningAway);

            if (horseArrival == HorseArrival.Late)
            {
                Assert.True(registry.TryGetAgentInfo(mountId, out var mount));
                Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));
            }
            else Assert.False(registry.TryGetAgentInfo(mountId, out _));
        });
    }

    [Fact]
    public void RiderOnlyTransferLeavesHorseBehindAndRecoveryPreservesLaterPanic()
    {
        WithAdoptedRider(scenario =>
        {
            var info = scenario.Rider;
            var rider = info.Agent;
            var mountId = Guid.NewGuid();
            Assert.True(scenario.Registry.TryRegisterAgent("A", mountId, scenario.Horse));
            var revision = ArmyCommand.AuthorityRevision(1, 2);
            var mounted = new ArmyTransfer(info.AgentId, 1, revision, mountId);
            scenario.BindActive(hostEpoch: 1, revision: 2, mounted);
            Assert.Equal("C", info.CurrentAuthority);
            Assert.True(scenario.Registry.TryGetAgentInfo(mountId, out var mount));
            Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));

            // The next decision explicitly moves only the rider, even on a still-mounted peer.
            rider.MountAgent = scenario.Horse;
            var dismounted = new ArmyTransfer(info.AgentId, 2, ArmyCommand.AuthorityRevision(1, 3), Guid.Empty);
            scenario.BindActive(hostEpoch: 1, revision: 3, dismounted);
            Assert.Equal("A", info.CurrentAuthority);
            Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));

            // Recovery advances movement authority without undoing a panic after that transfer.
            rider.Formation = null;
            rider.IsRunningAway = true;
            scenario.BindActive(hostEpoch: 2, revision: 4, dismounted);
            Assert.Equal(ArmyCommand.AuthorityRevision(2), info.AuthorityRevision);
            Assert.True(rider.IsRunningAway);
            Assert.Null(rider.Formation);
        });
    }

    private sealed record MountedTransfer(ArmyCommand Command, INetworkAgentRegistry Registry,
        CoopAgentInfo Rider, Agent Horse, NetworkArmyLayout Layout, ArmyClaim[] Claims)
    {
        public void BindActive(int hostEpoch, int revision, params ArmyTransfer[] transfers) =>
            Command.Bind(new NetworkArmyPlan(Layout.InstanceId, Layout.LeaderId, Layout, hostEpoch, revision,
                Claims, ArmyPlanPhase.Active, transfers: transfers));
    }

    private void WithAdoptedRider(Action<MountedTransfer> exercise)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C");
        var client = Clients.Last();
        var characterId = CreateRegisteredObject<CharacterObject>();
        client.Call(() =>
        {
            var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-B" });
            var (mock, _, members, command) = CreateCommand(fixture, client, battleId, army,
                new BattleHostAssignment("A", new[] { "B", "C" }, 1));
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var troop));
            var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-B");
            var rider = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                .Controller(AgentControllerType.None));
            var horse = mock.SpawnMount(rider);
            rider.Formation = mock.AttackerTeam.GetFormation(FormationClass.Infantry).Shell;
            var riderId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", riderId, rider));
            Assert.True(registry.TryGetAgentInfo(riderId, out var info));
            var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
            var claims = new[]
            {
                new ArmyClaim("B", Guid.NewGuid(), slot: 0, generation: 0, captain: true),
                new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true),
            };
            var scenario = new MountedTransfer(command, registry, info, horse, layout, claims);
            scenario.BindActive(hostEpoch: 1, revision: 1);

            // B disconnected after A accepted the move. Only C heard the disconnect before the decision.
            members.Depart("B", ArmyDeparture.Disconnected);
            Assert.True(registry.TryTransferAuthority("A", riderId));
            exercise(scenario);
        });
    }

    [Fact]
    public void MountedTroopFollowsCaptainThenLeaderAndHostWithoutMovingItsPlayerOrChangingItsParty()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var soldier = CreateRegisteredObject<CharacterObject>();
        var support = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-C" });
        var riderId = Guid.NewGuid();
        var horseId = Guid.NewGuid();
        var heroId = Guid.NewGuid();
        var layout = new NetworkArmyLayout(battleId, "A", 1, new[]
        {
            new ArmyFormation(0, new[] { riderId, heroId }, DeploymentFormationClass.Cavalry, 0),
        });
        var plan = new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 2, new[]
        {
            new ArmyClaim("B", Guid.NewGuid(), slot: 0, generation: 0, captain: true),
            new ArmyClaim("C", heroId, slot: 0, generation: 0, captain: false),
        }, ArmyPlanPhase.Frozen);

        foreach (int index in new[] { A, B, C })
        {
            var client = clients[index];
            client.Call(() =>
            {
                var (mock, session, members, command) = CreateCommand(fixture, client, battleId, army,
                    new BattleHostAssignment("B", new[] { "A", "C" }, 1));
                var registry = client.Resolve<INetworkAgentRegistry>();
                var (rider, player, origin) = SpawnParty(index == C);
                Assert.True(registry.TryGetAgentInfo(riderId, out var info));
                Assert.True(registry.TryGetAgentInfo(horseId, out var mount));
                Assert.True(AgentMirror.TryGet(rider, out var mirror));

                // B captains the mounted troops. C keeps control of the support hero.
                command.Apply(plan);
                Assert.Equal(index == B, command.CanOrder(0));
                Assert.Equal(index == A, command.CanOrder(1));
                AssertSimulatedBy("B");
                if (index == B) Assert.True(mirror.IsAiPaused);
                Assert.Equal(index == C ? AgentControllerType.Player : AgentControllerType.None, player.Controller);
                Assert.True(registry.TryGetAgentInfo(heroId, out var playerInfo));
                Assert.Equal("C", playerInfo.CurrentAuthority);

                // Both uncaptained slots belong to A. Only the first move changes authority.
                command.Bind(new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 3, plan.Claims, ArmyPlanPhase.Active));
                Assert.True(command.Assign(info, 1));
                Assert.True(command.Assign(info, 2));
                long afterMove = ArmyCommand.AuthorityRevision(1) + 1;
                Assert.Equal(afterMove, info.AuthorityRevision);
                Assert.Equal(afterMove, mount.AuthorityRevision);
                AssertSimulatedBy("A");
                if (index == A)
                {
                    Assert.False(mirror.IsAiPaused);
                    Assert.Equal(1, mirror.ClearTargetFrameCalls);
                    Assert.True(AgentMirror.TryGet(mount.Agent, out var mountMirror));
                    Assert.Equal(1, mountMirror.ClearTargetFrameCalls);
                }

                // Host B simulates the orphan without gaining command.
                members.Depart("A", ArmyDeparture.Disconnected);
                command.RefreshAuthority();
                Assert.Null(command.Commander(2));
                Assert.False(command.CanOrder(2));
                Assert.Equal(index == B, command.CanOrder(0));
                Assert.Same(mock.AttackerTeam.GetFormation((FormationClass)2).Shell, rider.Formation);
                AssertSimulatedBy("B");
                Assert.Equal("C", info.OriginalOwner);
                Assert.Same(origin, rider.Origin);
                Assert.Equal(17, origin.UniqueSeed);
                Assert.Equal("party-C", origin.MapEventPartyId);
                if (index == B)
                    Assert.Equal(MovementOrder.MovementOrderEnum.Charge, mock.AttackerTeam.GetFormation((FormationClass)2).Order);

                void AssertSimulatedBy(string controllerId)
                {
                    Assert.Equal(controllerId, info.CurrentAuthority);
                    Assert.Equal(controllerId, mount.CurrentAuthority);
                    var control = session.IsOwn(controllerId) ? AgentControllerType.AI : AgentControllerType.None;
                    Assert.True(control == rider.Controller,
                        $"Peer {session.OwnControllerId} expected {control} for rider simulated by {controllerId}");
                }

                (Agent Rider, Agent Player, CoopAgentOrigin Origin) SpawnParty(bool localPlayer)
                {
                    Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(soldier, out var troop));
                    var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-C");
                    var rider = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                        .Controller(localPlayer ? AgentControllerType.AI : AgentControllerType.None));
                    var horse = mock.SpawnMount(rider);
                    Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(support, out var character));
                    Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[C], out var hero));
                    character.HeroObject = hero;
                    var player = mock.SpawnAgent(new AgentBuildData(character).Team(mock.AttackerTeam.Shell)
                        .Controller(localPlayer ? AgentControllerType.Player : AgentControllerType.None));
                    Assert.True(registry.TryRegisterAgent("C", heroId, player));
                    Assert.True(registry.TryRegisterAgent("C", riderId, rider));
                    Assert.True(registry.TryRegisterAgent("C", horseId, horse));
                    return (rider, player, origin);
                }
            });
        }
    }

    private static (MockMission Mission, IBattleSession Session, ArmyMembership Members, ArmyCommand Command) CreateCommand(
        MissionEngineFixture fixture, EnvironmentInstance client, string battleId, BattleArmy army, BattleHostAssignment roles)
    {
        var mock = fixture.CreateMission(client);
        var session = client.Resolve<CoopBattleController>().Session;
        session.TryBegin(battleId);
        client.Resolve<IBattleHostRegistry>().Set(battleId, roles);
        var members = new ArmyMembership(session, client.Resolve<IPlayerManager>());
        members.Enter(new[] { army });
        var command = new ArmyCommand(session, client.Resolve<ICoopMissionComponent>(),
            client.Resolve<IAgentFormationAssigner>(), members, army);
        return (mock, session, members, command);
    }

    [Theory]
    [InlineData("C")]
    [InlineData("enemy")]
    public void CaptainAndLeaderOrderTheirOwnSlotsAndOnlyTheHostChargesAFallenCaptainsTroops(string hostId)
    {
        NpcReleaseMockPatches.Apply();
        using var fixture = new MissionEngineFixture();
        var (battleId, _, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var leaderCharacter = CreateRegisteredObject<CharacterObject>();
        var captainCharacter = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-C" });
        var roles = new BattleHostAssignment(hostId, new[] { "A", "B", "C", "enemy" }.Where(id => id != hostId).ToArray(), 1);
        var captainId = Guid.NewGuid();
        var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
        var plan = new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 2,
            new[] { new ArmyClaim("B", captainId, slot: 0, generation: 0, captain: true) }, ArmyPlanPhase.Active);

        foreach (int index in new[] { A, Enemy, B, C })
        {
            var client = clients[index];
            client.Call(() =>
            {
                var (mock, session, members, command) = CreateCommand(fixture, client, battleId, army, roles);
                bool member = index != Enemy;
                mock.PlayerTeam = member ? mock.AttackerTeam : mock.DefenderTeam;
                var slots = new MBList<Formation>();
                for (int slot = 0; slot < (int)FormationClass.NumberOfRegularFormations; slot++)
                    slots.Add(mock.AttackerTeam.GetFormation((FormationClass)slot).Shell);
                var orders = GiveNativeSeats(mock.AttackerTeam.Shell, slots);
                var leader = SpawnHero("A", heroes[A], leaderCharacter, Guid.NewGuid());
                var captain = SpawnHero("B", heroes[B], captainCharacter, captainId);
                SpawnSoldier(slot: 0, seed: 17);
                SpawnSoldier(slot: 1, seed: 18);
                Assert.True(MockFormation.ForShell(slots[0], out var captainSlot));
                Assert.True(MockFormation.ForShell(slots[1], out var leaderSlot));

                command.Bind(plan);
                Assert.Same(member ? captain : null, slots[0].PlayerOwner);
                Assert.Same(member ? captain : null, slots[0].Captain);
                Assert.Same(member ? leader : null, slots[1].PlayerOwner);
                Assert.Null(slots[1].Captain);
                if (member)
                {
                    Assert.Equal(index == B, orders.IsFormationListening(slots[0]));
                    Assert.Equal(index == A, orders.IsFormationListening(slots[1]));
                }
                Assert.NotEqual(MovementOrder.MovementOrderEnum.Charge, captainSlot.Order);

                members.RecordFallen("B");
                command.RefreshAuthority();
                Assert.Null(slots[0].PlayerOwner);
                Assert.Null(slots[0].Captain);
                Assert.Same(member ? leader : null, slots[1].PlayerOwner);
                if (member)
                {
                    Assert.False(orders.IsFormationListening(slots[0]));
                    Assert.Equal(index == A, orders.IsFormationListening(slots[1]));
                }
                Assert.Equal(session.IsLocalHost, captainSlot.Order == MovementOrder.MovementOrderEnum.Charge);
                Assert.NotEqual(MovementOrder.MovementOrderEnum.Charge, leaderSlot.Order);

                Agent SpawnHero(string controller, string heroId, string characterId, Guid agentId)
                {
                    Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
                    Assert.True(client.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                    character.HeroObject = hero;
                    var agent = mock.SpawnAgent(new AgentBuildData(character).Team(mock.AttackerTeam.Shell)
                        .Controller(AgentControllerType.None));
                    Assert.True(client.Resolve<INetworkAgentRegistry>().TryRegisterAgent(controller, agentId, agent));
                    return agent;
                }

                void SpawnSoldier(int slot, int seed)
                {
                    Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                    var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(seed), "party-C");
                    var agent = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                        .Controller(AgentControllerType.None));
                    agent.Formation = slots[slot];
                    Assert.True(client.Resolve<INetworkAgentRegistry>().TryRegisterAgent("C", Guid.NewGuid(), agent));
                }
            });
        }
    }

    [Theory]
    [InlineData("A", false)]
    [InlineData("A", true)]
    [InlineData("B", false)]
    [InlineData("B", true)]
    public void ReturningCommanderTakesBackItsSeatOnAnotherPlayersScreen(string returning, bool freshHero)
    {
        NpcReleaseMockPatches.Apply();
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var client = Clients.Last();
        var characterId = CreateRegisteredObject<CharacterObject>();
        bool captain = returning == "B";
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, AttackerPartyIds(partyIds[A], partyIds[B], partyIds[C]));
        client.Call(() =>
        {
            var (mock, _, members, command) = CreateCommand(fixture, client, battleId, army,
                new BattleHostAssignment("C", new[] { "A", "B" }, 1));
            mock.PlayerTeam = mock.AttackerTeam;
            var slots = new MBList<Formation> { mock.AttackerTeam.GetFormation(FormationClass.Infantry).Shell };
            GiveNativeSeats(mock.AttackerTeam.Shell, slots);
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[captain ? B : A], out var hero));
            character.HeroObject = hero;
            var (firstId, commander) = SpawnHero();
            var claims = captain
                ? new[] { new ArmyClaim("B", firstId, slot: 0, generation: 0, captain: true) } : Array.Empty<ArmyClaim>();
            var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
            command.Bind(new NetworkArmyPlan(battleId, "A", layout, 1, 2, claims, ArmyPlanPhase.Active));
            Assert.Same(commander, slots[0].PlayerOwner);

            // A lost connection leaves the hero with the host. A deliberate leave removes it.
            members.Depart(returning, freshHero ? ArmyDeparture.Withdrawn : ArmyDeparture.Disconnected);
            if (freshHero) Assert.True(registry.RemoveAgent(firstId));
            else Assert.True(registry.TryTransferAuthority("C", firstId));
            command.RefreshAuthority();
            Assert.Null(slots[0].PlayerOwner);

            // The campaign announces the return before the hero is handed back or fielded again.
            members.Return(returning);
            command.RefreshAuthority();
            if (freshHero)
            {
                (var freshId, commander) = SpawnHero();
                Assert.True(registry.TryGetAgentInfo(freshId, out var info));
                command.ApplyPending(info);
            }
            Assert.Same(commander, slots[0].PlayerOwner);
            Assert.False(slots[0].IsAIControlled);

            (Guid Id, Agent Agent) SpawnHero()
            {
                var id = Guid.NewGuid();
                var origin = new CoopAgentOrigin(character, null, -1, null, new UniqueTroopDescriptor(19),
                    army.MapEventPartyIds[captain ? 1 : 0]);
                var agent = mock.SpawnAgent(new AgentBuildData(character).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                    .Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent(returning, id, agent));
                return (id, agent);
            }
        });
    }

    [Fact]
    public void AdoptedHeroInTheGeneralsFormationKeepsChargingInsteadOfWaitingBehindTheLine()
    {
        NpcReleaseMockPatches.Apply();
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var host = Clients.First();
        var characterId = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, AttackerPartyIds(partyIds[A], partyIds[B], partyIds[C]));
        host.Call(() =>
        {
            var (mock, _, members, command) = CreateCommand(fixture, host, battleId, army,
                new BattleHostAssignment("A", new[] { "B", "C" }, 1));
            Assert.True(host.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
            Assert.True(host.ObjectManager.TryGetObject<Hero>(heroes[B], out var hero));
            character.HeroObject = hero;
            var origin = new CoopAgentOrigin(character, null, -1, null, new UniqueTroopDescriptor(19), army.MapEventPartyIds[1]);
            var agent = mock.SpawnAgent(new AgentBuildData(character).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                .Controller(AgentControllerType.None));
            // Native deployment moves every player hero here, whatever seat they claimed.
            var generals = mock.AttackerTeam.GetFormation(FormationClass.NumberOfRegularFormations);
            agent.Formation = generals.Shell;
            var waitBehindLine = GiveNativeGeneralAi(generals.Shell);
            var id = Guid.NewGuid();
            var registry = host.Resolve<INetworkAgentRegistry>();
            Assert.True(registry.TryRegisterAgent("B", id, agent));
            var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
            command.Bind(new NetworkArmyPlan(battleId, "A", layout, 1, 2,
                new[] { new ArmyClaim("C", Guid.NewGuid(), slot: 0, generation: 0, captain: true) }, ArmyPlanPhase.Active));
            Assert.Equal(1f, waitBehindLine.WeightFactor);

            members.Depart("B", ArmyDeparture.Disconnected);
            Assert.True(registry.TryTransferAuthority("A", id));
            command.RefreshAuthority();

            Assert.Equal(MovementOrder.MovementOrderEnum.Charge, generals.Order);
            // The formation AI replaces that order on its next tick with whatever its heaviest behavior wants.
            Assert.Equal(0f, waitBehindLine.WeightFactor);
            Assert.Equal(1f, generals.Shell.AI.GetBehavior<BehaviorCharge>().WeightFactor);
        });
    }

    private static BehaviorGeneral GiveNativeGeneralAi(Formation formation)
    {
        var ai = ObjectHelper.SkipConstructor<FormationAI>();
        var general = ObjectHelper.SkipConstructor<BehaviorGeneral>();
        general.WeightFactor = 1f;
        AccessTools.Field(typeof(FormationAI), "_behaviors").SetValue(ai, new List<BehaviorComponent>
        {
            general, ObjectHelper.SkipConstructor<BehaviorCharge>(), ObjectHelper.SkipConstructor<BehaviorPullBack>(),
            ObjectHelper.SkipConstructor<BehaviorStop>(), ObjectHelper.SkipConstructor<BehaviorReserve>(),
        });
        AccessTools.Property(typeof(Formation), nameof(Formation.AI)).SetValue(formation, ai);
        return general;
    }

    // Mock teams have no native seat list, so command assignment is skipped unless a test supplies one.
    // Every slot starts selected, as native role assignment leaves it for the local general.
    private static OrderController GiveNativeSeats(Team team, MBList<Formation> slots)
    {
        var orders = ObjectHelper.SkipConstructor<OrderController>();
        AccessTools.Field(typeof(OrderController), "_selectedFormations").SetValue(orders, new MBList<Formation>(slots));
        orders.simulationFormations = slots.ToDictionary(slot => slot);
        AccessTools.Field(typeof(Team), "_orderControllers").SetValue(team, new List<OrderController> { orders, orders });
        AccessTools.Property(typeof(Team), nameof(Team.FormationsIncludingEmpty)).SetValue(team, slots);
        return orders;
    }
}
