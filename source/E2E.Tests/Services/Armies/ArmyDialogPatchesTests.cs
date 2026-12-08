using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Tests.Utils;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Armies;

public class ArmyDialogPatchesTests : MapEventTestBase, IDisposable
{
    private static Hero oneToOneConversationHero;
    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private IEnumerable<EnvironmentInstance> Clients => TestEnvironment.Clients;
    private IEnumerable<EnvironmentInstance> AllEnvironmentInstances => Clients.Append(Server);

    public ArmyDialogPatchesTests(ITestOutputHelper output) : base(output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose() => TestEnvironment.Dispose();

    public (string armyId, string leaderPartyId) SetupArmyWithMember(string partyId)
    {
        var leaderPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var armyId = TestEnvironment.CreateRegisteredObject<Army>();

        foreach (var instance in AllEnvironmentInstances)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
                Assert.True(instance.ObjectManager.TryGetObject<Army>(armyId, out var army));

                using (new AllowedThread())
                {
                    army.LeaderParty = leaderParty;

                    var partiesField = AccessTools.Field(typeof(Army), "_parties");
                    if (army._parties == null)
                        partiesField.SetValue(army, new MBList<MobileParty>());

                    army._parties.Add(leaderParty);
                    army._parties.Add(party);
                    leaderParty._army = army;
                    party._army = army;
                    party.AttachedTo = leaderParty;
                }

                Assert.Same(leaderParty, army.LeaderParty);
                Assert.NotSame(party, army.LeaderParty);
            });
        }

        return (armyId, leaderPartyId);
    }

    [Fact]
    public void Test_game_menu_army_join_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        SetMockPlayerEncounter(client, leaderPartyId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            party.Army = null;
        });
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.game_menu_army_join_on_consequence)));

        AssertJoinedArmy(AllEnvironmentInstances, partyId, armyId, expectAttached: true);
    }

    [Fact]
    public void Test_lord_considers_army_on_consequence() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_army_on_consequence),
            playerIsLeader: false, expectAttached: true);

    [Fact]
    public void Test_conversation_lord_tell_gathering_player_joined_on_consequence() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.conversation_lord_tell_gathering_player_joined_on_consequence),
            playerIsLeader: false, expectAttached: false);

    [Fact]
    public void Test_lord_considers_joining_player_army_on_consequence() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_joining_player_army_on_consequence),
            playerIsLeader: true, expectAttached: true);

    [Fact]
    public void Test_game_menu_encounter_abandon_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        var mapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>();
        SetMockPlayerEncounter(client, leaderPartyId, mapEventId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
            mapEvent.SetBattleType(MapEvent.BattleTypes.FieldBattle);
            MapEventSide side1 = new MapEventSide(mapEvent, BattleSideEnum.Defender, party.Party);
            MapEventSide side2 = new MapEventSide(mapEvent, BattleSideEnum.Attacker, leaderParty.Party);
            mapEvent._sides = new[] { side1, side2 };
        });
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.game_menu_encounter_abandon_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_leave_army_after_attack_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.leave_army_after_attack_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_menu_siege_strategies_passive_wait_leave_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(SiegeEventCampaignBehavior),
            nameof(SiegeEventCampaignBehavior.menu_siege_strategies_passive_wait_leave_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_menu_siege_leave_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages();

        client.Call(() => 
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            party._currentSettlement = client.CreateRegisteredObject<Settlement>("settlement1");
            InvokeMethod(
                typeof(SiegeEventCampaignBehavior),
                nameof(SiegeEventCampaignBehavior.menu_siege_leave_on_consequence));
        });

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_break_in_leave_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        var besiegerCamp = Server.CreateRegisteredObject<BesiegerCamp>("TestCamp");
        Server.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            party.AttachedTo = null;
        });
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            using (new AllowedThread())
            {
                party._besiegerCamp = besiegerCamp;
            }
            InvokeMethod(
                typeof(EncounterGameMenuBehavior),
                nameof(EncounterGameMenuBehavior.break_in_leave_consequence));
        });

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_wait_menu_end_raiding_at_army_by_leaving_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_leaving_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_wait_menu_end_raiding_at_army_by_abandoning_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        ArmyDisbandCostTests.SetMainParty(client, leaderPartyId);
        Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty);
        Server.ObjectManager.TryGetId(leaderParty.LeaderHero, out var leaderHeroId);
        RegisterPlayer(client, "leaderhero", leaderHeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            party.Army = null;
        });
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_abandoning_on_consequence)));

        AssertAbandonedArmy(AllEnvironmentInstances, leaderPartyId, armyId);
    }

    [Fact]
    public void Test_wait_menu_army_leave_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(PlayerArmyWaitBehavior),
            nameof(PlayerArmyWaitBehavior.wait_menu_army_leave_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_wait_menu_army_abandon_on_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var Party);
        Server.ObjectManager.TryGetId(Party.LeaderHero, out var leaderHeroId);
        RegisterPlayer(client, "leaderhero", leaderHeroId);
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(PlayerArmyWaitBehavior),
            nameof(PlayerArmyWaitBehavior.wait_menu_army_abandon_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    [Fact]
    public void Test_player_kicked_out_from_army_consequence()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(PlayerArmyWaitBehavior),
            nameof(PlayerArmyWaitBehavior.player_kicked_out_from_army_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
    }

    /// <param name="playerIsLeader">
    /// true: client's main party is the army leader, conversation hero belongs to the member party.
    /// false: client's main party is the member, conversation hero belongs to the leader party.
    /// </param>
    private void RunConversationTest(string methodName, bool playerIsLeader, bool expectAttached)
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);

        ArmyDisbandCostTests.SetMainParty(client, playerIsLeader ? leaderPartyId : partyId);
        var heroPartyId = playerIsLeader ? partyId : leaderPartyId;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(heroPartyId, out var heroParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            hero.PartyBelongedTo = heroParty;
            party.Army = null;
        });
        ClearMessages();

        var harmony = new Harmony($"{nameof(ArmyDialogPatchesTests)}.{Guid.NewGuid():N}");
        client.Call(() =>
        {
            try
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                oneToOneConversationHero = hero;
                harmony.Patch(
                    AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.OneToOneConversationHero)),
                    prefix: new HarmonyMethod(AccessTools.Method(
                        typeof(ArmyDialogPatchesTests), nameof(GetOneToOneConversationHeroPrefix))));
                InvokeMethod(typeof(LordConversationsCampaignBehavior), methodName);
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
                oneToOneConversationHero = null;
            }
        });

        AssertJoinedArmy(Clients, partyId, armyId, expectAttached);
    }

    private void ClearMessages()
    {
        foreach (var instance in AllEnvironmentInstances)
        {
            instance.InternalMessages.Clear();
            instance.NetworkSentMessages.Clear();
        }
    }

    private void AssertJoinedArmy(IEnumerable<EnvironmentInstance> instances, string partyId, string armyId, bool expectAttached)
    {
        Assert.Single(Clients.First().InternalMessages.GetMessages<MobilePartyInArmyAdded>());

        foreach (var instance in instances)
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(instance.ObjectManager.TryGetObject<Army>(armyId, out var army));
            Assert.NotNull(army);
            Assert.Equal(party.Army, army);
            if (expectAttached)
                Assert.Equal(party.AttachedTo, army.LeaderParty);
            else
                Assert.Null(party.AttachedTo);
            Assert.Contains(party, army._parties);
        }
    }

    private void AssertLeftArmy(IEnumerable<EnvironmentInstance> instances, string partyId, string armyId)
    {
        foreach (var instance in instances)
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(instance.ObjectManager.TryGetObject<Army>(armyId, out var army));
            Assert.NotNull(army);
            Assert.Null(party.Army);
            Assert.DoesNotContain(party, army._parties);
        }
    }

    private void AssertAbandonedArmy(IEnumerable<EnvironmentInstance> instances, string partyId, string armyId)
    {
        Assert.Single(Clients.First().InternalMessages.GetMessages<AbandonArmy>());
        Assert.Single(Clients.First().NetworkSentMessages.GetMessages<NetworkAbandonArmy>());

        Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
        Assert.False(Server.ObjectManager.TryGetObject<Army>(armyId, out var _));
        Assert.Null(party.Army);
        Assert.Single(Server.InternalMessages.GetMessages<NetworkAbandonArmy>());

        foreach (var instance in Clients)
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party1));
            Assert.False(instance.ObjectManager.TryGetObject<Army>(armyId, out var _));
            Assert.Null(party1.Army);
            //Clients will get 2 messages instead of one, since the server calls disperseinternal
            //after the party leader has been removed, which loops over all the party members and
            //removes their army, including the leaderparty
            // 2nd message doesnt matter, since the army removal checks first if the party has already been removed
            Assert.Equal(2, instance.InternalMessages.GetMessages<NetworkRemovePartyInArmy>().Count());
        }
    }
    private static void InvokeMethod(Type classType, string methodName)
    {
        var method = AccessTools.Method(classType, methodName);
        Assert.NotNull(method);

        var behavior = ObjectHelper.SkipConstructor(classType);
        var args = new object[method.GetParameters().Length];
        method.Invoke(behavior, args);
    }

    private static bool GetOneToOneConversationHeroPrefix(ref Hero __result)
    {
        __result = oneToOneConversationHero;
        return false;
    }

    private void RegisterPlayer(EnvironmentInstance client, string controllerId, string heroId)
    {
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            var player = new Player(controllerId, heroId, null, null, null);
            Assert.True(playerManager.AddPlayer(player));
            playerManager.TrySetPeer(player, client.NetPeer);
        });
    }
}