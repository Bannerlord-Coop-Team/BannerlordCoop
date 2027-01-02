using Common;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Armies.Messages;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using Xunit.Abstractions;
using static E2E.Tests.Services.Armies.ArmyTestHelpers;

namespace E2E.Tests.Services.Armies;

public class ArmyDialogPatchesTests : MapEventTestBase
{
    private static EnvironmentInstance serverToPump;
    private static void PumpServerPrefix() => serverToPump.PumpGameThread();
    private static Hero oneToOneConversationHero;
    private IEnumerable<EnvironmentInstance> AllEnvironmentInstances => Clients.Append(Server);

    public ArmyDialogPatchesTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PlayerJoinsTheLordsArmyOnServerAndClients()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(TestEnvironment);
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages(TestEnvironment);

        client.Call(() => InvokeMethod(
            typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.game_menu_army_join_on_consequence)));

        AssertJoinedArmy(AllEnvironmentInstances, partyId, armyId, expectAttached: true);
    }

    [Fact]
    public void LordConsidersArmy_JoinsTheLordsArmyOnServerAndClients() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_army_on_consequence),
            playerIsLeader: false, expectAttached: true);

    [Fact]
    public void LordConsidersArmyWhilePlayerInsideSettlement()
    {
        var joiningClient = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(TestEnvironment);
        var harmony = new Harmony($"{nameof(ArmyDialogPatchesTests)}.{Guid.NewGuid():N}");
        using var menu = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));
        SetMainParty(joiningClient, partyId);
        SetMockPlayerEncounter(joiningClient, leaderPartyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            hero.PartyBelongedTo = leaderParty;
        });
        ClearMessages(TestEnvironment);
        Server.Resolve<TestNetworkRouter>().ReceiveContext = TestNetworkReceiveContext.PollerThread;
        joiningClient.Call(() =>
        {
            try
            {
                Assert.True(joiningClient.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.True(joiningClient.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                Assert.True(joiningClient.ObjectManager.TryGetObject<Army>(armyId, out var army));
                var settlement = joiningClient.CreateRegisteredObject<Settlement>("settlement1");
                settlement._partiesCache = new MBList<MobileParty> { party };
                party._currentSettlement = settlement;
                Assert.True(PlayerEncounter.InsideSettlement);
                oneToOneConversationHero = hero;
                harmony.Patch(
                    AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.OneToOneConversationHero)),
                    prefix: new HarmonyMethod(AccessTools.Method(
                        typeof(ArmyDialogPatchesTests), nameof(GetOneToOneConversationHeroPrefix))));
                serverToPump = Server;
                harmony.Patch(
                    AccessTools.Method(typeof(GameThread), nameof(GameThread.WaitWhilePumping)),
                    prefix: new HarmonyMethod(AccessTools.Method(
                        typeof(ArmyDialogPatchesTests), nameof(PumpServerPrefix))));

                InvokeMethod(
                typeof(LordConversationsCampaignBehavior),
                nameof(LordConversationsCampaignBehavior.lord_considers_army_on_consequence));
                Assert.Same(MobileParty.MainParty.Army, army);
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
                oneToOneConversationHero = null;
                serverToPump = null;
            }
        });
        Server.PumpGameThread();
        foreach (var client in Clients)
            client.PumpGameThread();

        Assert.Single(menu.MenusFor(joiningClient), id => id == "army_wait_at_settlement");

        AssertJoinedArmy(AllEnvironmentInstances, partyId, armyId, true);

        Assert.Equal(1, menu.CountFor(joiningClient));
    }

    [Fact]
    public void GatheringLordConversation_JoinsArmyWithoutAttachingOnServerAndClients() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.conversation_lord_tell_gathering_player_joined_on_consequence),
            playerIsLeader: false, expectAttached: false);

    [Fact]
    public void LordAgreesToJoinPlayerArmy_AddsLordPartyOnServerAndClients() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_joining_player_army_on_consequence),
            playerIsLeader: true, expectAttached: true);

    [Fact]
    public void PlayerLeavesArmyAfterAttack()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetMainParty(client, partyId);
        var (armyId, leaderPartyId) = SetupArmyWithMember(TestEnvironment);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<Army>(armyId, out var army));
            party.Army = army;
            party.AttachedTo = army.LeaderParty;
        });
        SetMockPlayerEncounter(client, leaderPartyId);
        ClearMessages(TestEnvironment);

        client.Call(() => InvokeMethod(
            typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.leave_army_after_attack_on_consequence)));

        foreach (var instance in AllEnvironmentInstances)
        {
            AssertOutOfArmy(instance, partyId, armyId);
        }
    }

    [Fact]
    public void PlayerAsksLordToJoinArmy_ChargesInfluenceOnceOnServer()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(TestEnvironment);
        var harmony = new Harmony($"{nameof(ArmyDialogPatchesTests)}.{Guid.NewGuid():N}");
        SetMainParty(client, leaderPartyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            hero.PartyBelongedTo = party;
        });

        foreach (var instance in AllEnvironmentInstances)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Clan>(clanId, out var clan));
                clan._influence = 100f;
            });
        }
        ClearMessages(TestEnvironment);

        client.Call(() =>
        {
            var previousClan = Campaign.Current.PlayerDefaultFaction;
            try
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                Assert.True(client.ObjectManager.TryGetObject<Clan>(clanId, out var clan));
                Campaign.Current.PlayerDefaultFaction = clan;
                oneToOneConversationHero = hero;
                harmony.Patch(
                    AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.OneToOneConversationHero)),
                    prefix: new HarmonyMethod(AccessTools.Method(
                        typeof(ArmyDialogPatchesTests), nameof(GetOneToOneConversationHeroPrefix))));
                harmony.Patch(
                    AccessTools.Method(typeof(DefaultArmyManagementCalculationModel),
                        nameof(DefaultArmyManagementCalculationModel.CalculatePartyInfluenceCost)),
                    prefix: new HarmonyMethod(AccessTools.Method(
                        typeof(ArmyDialogPatchesTests), nameof(FixedInfluenceCostPrefix))));

                InvokeMethod(
                    typeof(LordConversationsCampaignBehavior),
                    nameof(LordConversationsCampaignBehavior.player_ask_to_join_players_army_on_consequence));
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
                oneToOneConversationHero = null;
                Campaign.Current.PlayerDefaultFaction = previousClan;
            }
        });

        foreach (var instance in AllEnvironmentInstances)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Clan>(clanId, out var clan));
                Assert.Equal(70f, clan.Influence);
                AssertOutOfArmy(instance, partyId, armyId);
            });
        }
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
        var (armyId, leaderPartyId) = SetupArmyWithMember(TestEnvironment);
        var heroPartyId = playerIsLeader ? partyId : leaderPartyId;
        var harmony = new Harmony($"{nameof(ArmyDialogPatchesTests)}.{Guid.NewGuid():N}");
        SetMainParty(client, playerIsLeader ? leaderPartyId : partyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(heroPartyId, out var heroParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            hero.PartyBelongedTo = heroParty;
        });
        ClearMessages(TestEnvironment);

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

        AssertJoinedArmy(AllEnvironmentInstances, partyId, armyId, expectAttached);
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

    private static bool GetOneToOneConversationHeroPrefix(ref Hero __result)
    {
        __result = oneToOneConversationHero;
        return false;
    }

    private static bool FixedInfluenceCostPrefix(ref int __result)
    {
        __result = 30;
        return false;
    }
}