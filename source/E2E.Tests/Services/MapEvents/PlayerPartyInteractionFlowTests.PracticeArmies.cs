using Common.Logging;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Util;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Armies.Patches;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages.Start;
using HarmonyLib;
using Serilog.Events;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

// An army is no way around the practice join rule: nobody merges into a practice player's army during the battle.
public partial class PlayerPartyInteractionFlowTests
{
    [Fact]
    public void PlayerJoiningArmyOfPracticePlayer_StaysOutOfTheArmyAndBattleEverywhere_AndCanStillJoinThroughHelp()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var (armyId, joinerId) = CreateArmyAndJoiner(initiatorId);
        var mapEventId = StartPracticeBattle((initiatorId, responderId));

        JoinArmyFromClient(armyId, joinerId);

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var joiner = instance.GetRegisteredObject<MobileParty>(joinerId);
                var mapEvent = instance.GetRegisteredObject<MapEvent>(mapEventId);
                Assert.Null(joiner.Army);
                Assert.Null(joiner.AttachedTo);
                Assert.Null(joiner.Party.MapEventSide);
                Assert.DoesNotContain(joiner, instance.GetRegisteredObject<Army>(armyId).Parties);
                Assert.DoesNotContain(mapEvent.InvolvedParties, party => party == joiner.Party);
            });
        }

        Assert.True(RequestJoin(Clients.First(), mapEventId, joinerId, BattleSideEnum.Attacker));
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var joiner = instance.GetRegisteredObject<MobileParty>(joinerId).Party;
                var attackers = instance.GetRegisteredObject<MapEvent>(mapEventId).AttackerSide;
                Assert.Same(attackers, joiner.MapEventSide);
                var battleParty = Assert.Single(attackers.Parties, party => party.Party == joiner);
                Assert.True(instance.ObjectManager.TryGetId(battleParty, out _));
            });
        }
    }

    [Fact]
    public void JoinArmyOption_OnceTheClientKnowsThePracticeBattle_OnlyClosesTheMenu_AndKeepsTheUpgradeTracker()
    {
        var players = CreateBattlePlayers("Practice");
        var (_, joinerId) = CreateArmyAndJoiner(players.InitiatorId);
        var mapEventId = StartPracticeBattle(players);
        var client = Clients.First();
        client.NetworkSentMessages.Clear();
        using var encounterFinishes = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)));

        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(mapEventId);
            client.Resolve<IPracticeBattleRegistry>().Mark(mapEvent);
            var tracker = mapEvent.TroopUpgradeTracker;
            Assert.NotNull(tracker);
            var joiner = client.GetRegisteredObject<MobileParty>(joinerId);
            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._encounteredParty = client.GetRegisteredObject<MobileParty>(players.InitiatorId).Party;

            // Only a client's own main party replaces the tracker when it enters a battle side.
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = joiner;
            Campaign.Current.PlayerEncounter = encounter;
            try
            {
                ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>().game_menu_army_join_on_consequence(null);
            }
            finally
            {
                Campaign.Current.PlayerEncounter = null;
                Campaign.Current.MainParty = previousMainParty;
            }

            Assert.Null(joiner.Army);
            Assert.Null(joiner.Party.MapEventSide);
            Assert.Same(tracker, mapEvent.TroopUpgradeTracker);
        }, JoinDisabledMethods);

        Assert.Equal(1, encounterFinishes.CountFor(client));
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkAddMobilePartyInArmy>());
    }

    [Fact]
    public void PlayerJoiningArmyOfPlayerInOrdinaryBattle_JoinsTheArmyAndBattle()
    {
        var players = CreateBattlePlayers("Army");
        var (armyId, joinerId) = CreateArmyAndJoiner(players.InitiatorId);
        StartOrdinaryBattle(players);

        JoinArmyFromClient(armyId, joinerId);

        Server.Call(() =>
        {
            var joiner = Server.GetRegisteredObject<MobileParty>(joinerId);
            Assert.Same(Server.GetRegisteredObject<Army>(armyId), joiner.Army);
            Assert.Same(Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party.MapEventSide, joiner.Party.MapEventSide);
        });
    }

    [Fact]
    public void GatheringAiArmyMember_ReachingPracticePlayer_StaysOutOfTheBattleEverywhere_AndMergesOnceItEnds()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var (armyId, memberId) = CreateGatheringAiMember(initiatorId);
        var mapEventId = StartPracticeBattle((initiatorId, responderId));
        AssertTargetsLeader(memberId, initiatorId);
        // The first client knows the battle is a practice one, the second does not.
        var (markedClient, unmarkedClient) = (Clients.First(), Clients.Last());
        markedClient.Call(() =>
            markedClient.Resolve<IPracticeBattleRegistry>().Mark(markedClient.GetRegisteredObject<MapEvent>(mapEventId)));
        unmarkedClient.Call(() => Assert.False(
            unmarkedClient.Resolve<IPracticeBattleRegistry>().IsPractice(unmarkedClient.GetRegisteredObject<MapEvent>(mapEventId))));
        Server.NetworkSentMessages.Clear();

        // A refusal names the party by its StringId, which is not its registry key.
        string? memberStringId = null;
        Server.Call(() => memberStringId = Server.GetRegisteredObject<MobileParty>(memberId).StringId);
        var refusals = new List<string>();
        void RecordRefusal(string message)
        {
            if (message.Contains($"\"{memberStringId}\"") && message.Contains("Refusing party"))
                refusals.Add(message);
        }
        OutputSinkManager.AddLogCallback(RecordRefusal, LogEventLevel.Warning);
        try
        {
            // The second tick tries the same merge again.
            for (int tick = 0; tick < 2; tick++)
            {
                TickArmy(initiatorId);
                AssertGatheringOutsideBattle(armyId, memberId, mapEventId);
                AssertTargetsLeader(memberId, initiatorId);
            }
            Assert.Empty(refusals);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMapEventPartyPending>());

            // The same party walking in is refused with a warning, so the listener would have caught a refused merge.
            AssertTargetsLeader(memberId, initiatorId);
            Server.Call(() => Assert.Equal((false, false), JoinDefenders(mapEventId, memberId)), JoinDisabledMethods);
            Assert.Single(refusals);
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(RecordRefusal);
        }
        // The refusal held the party, so it is sent to escort the leader again.
        Server.Call(() =>
        {
            using (new AllowedThread())
                Server.GetRegisteredObject<MobileParty>(memberId).SetShortTermBehavior(AiBehavior.EscortParty,
                    Server.GetRegisteredObject<MobileParty>(initiatorId).Party);
        });

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            Assert.True(Server.Resolve<IServerMapEventFinalizer>().TryFinalize(mapEvent));
        }, MapEventDisabledMethods);
        PumpServerAndClients();
        TickArmy(initiatorId);

        foreach (var instance in Clients.Append(Server))
            instance.Call(() => Assert.Same(instance.GetRegisteredObject<MobileParty>(initiatorId),
                instance.GetRegisteredObject<MobileParty>(memberId).AttachedTo));
    }

    [Fact]
    public void GatheringAiArmyMember_ReachingPlayerInOrdinaryBattle_MergesAndJoinsIt()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Ordinary");
        var (_, memberId) = CreateGatheringAiMember(initiatorId);
        StartOrdinaryBattle((initiatorId, responderId));

        TickArmy(initiatorId);

        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<MobileParty>(initiatorId);
            var member = Server.GetRegisteredObject<MobileParty>(memberId);
            Assert.Same(leader, member.AttachedTo);
            Assert.NotNull(member.Party.MapEventSide);
            Assert.Same(leader.Party.MapEventSide, member.Party.MapEventSide);
        });
    }

    // An army the leader leads, and a third player on the first client who is not in it yet.
    private (string ArmyId, string JoinerId) CreateArmyAndJoiner(string leaderId)
    {
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), JoinerId);

        string? armyId = null;
        Server.Call(() =>
        {
            var army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), Server.GetRegisteredObject<MobileParty>(leaderId),
                Army.ArmyTypes.Patrolling);
            Assert.True(Server.ObjectManager.TryGetId(army, out armyId));
        }, MapEventDisabledMethods);
        PumpServerAndClients();
        return (armyId!, joinerId);
    }

    // The client joins the army at once and tells the server, as the encounter menu's join option does.
    private void JoinArmyFromClient(string armyId, string joinerId)
    {
        var client = Clients.First();
        client.Call(() =>
        {
            var army = client.GetRegisteredObject<Army>(armyId);
            var joiner = client.GetRegisteredObject<MobileParty>(joinerId);
            using (new AllowedThread())
            {
                ArmyPatches.AddMobilePartyInArmy(joiner, army);
                army.AddPartyToMergedParties(joiner);
            }
            client.Resolve<IMessageBroker>().Publish(this, new MobilePartyInArmyAdded(army, joiner, true));
        }, JoinDisabledMethods);
        PumpServerAndClients();
    }

    // An AI party in the leader's army, standing at the leader and escorting it, but not merged into it yet.
    private (string ArmyId, string MemberId) CreateGatheringAiMember(string leaderId)
    {
        var memberId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string? armyId = null;
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<MobileParty>(leaderId);
            var member = Server.GetRegisteredObject<MobileParty>(memberId);
            var army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leader, Army.ArmyTypes.Patrolling);
            Assert.True(Server.ObjectManager.TryGetId(army, out armyId));
            member.Army = army;
            member.Position = leader.Position;
            using (new AllowedThread())
                member.SetShortTermBehavior(AiBehavior.EscortParty, leader.Party);
            Assert.Same(leader, member.ShortTermTargetParty);
            Assert.Null(member.AttachedTo);
        }, MapEventDisabledMethods);
        PumpServerAndClients();
        return (armyId!, memberId);
    }

    // The server's army tick, which merges members that reached their leader.
    private void TickArmy(string leaderId)
    {
        Server.Call(() =>
        {
            EnsureEncounterModel();
            Server.GetRegisteredObject<MobileParty>(leaderId).Army.Tick(null, null);
        }, MapEventDisabledMethods);
        PumpServerAndClients();
    }

    // Army.Tick merges only a member that targets its leader, so a lost target would also keep the member out.
    private void AssertTargetsLeader(string memberId, string leaderId)
        => Server.Call(() => Assert.Same(Server.GetRegisteredObject<MobileParty>(leaderId),
            Server.GetRegisteredObject<MobileParty>(memberId).ShortTermTargetParty));

    private void AssertGatheringOutsideBattle(string armyId, string memberId, string mapEventId)
    {
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var member = instance.GetRegisteredObject<MobileParty>(memberId);
                Assert.Same(instance.GetRegisteredObject<Army>(armyId), member.Army);
                Assert.Null(member.AttachedTo);
                Assert.Null(member.Party.MapEventSide);
                Assert.DoesNotContain(instance.GetRegisteredObject<MapEvent>(mapEventId).InvolvedParties, party => party == member.Party);
                Assert.False(instance.Resolve<IMapEventInitializationBarrier>().IsPartyPending(member.Party));
            });
        }
    }
}
