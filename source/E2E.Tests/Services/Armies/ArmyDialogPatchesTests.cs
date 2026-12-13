using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Armies;

public class ArmyDialogPatchesTests : MapEventTestBase
{
    private static Hero oneToOneConversationHero;
    private IEnumerable<EnvironmentInstance> AllEnvironmentInstances => Clients.Append(Server);

    public ArmyDialogPatchesTests(ITestOutputHelper output) : base(output)
    {
    }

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
    public void PlayerJoinsTheLordsArmyOnServerAndClients()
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
    public void LordConsidersArmy_JoinsTheLordsArmyOnServerAndClients() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_army_on_consequence),
            playerIsLeader: false, expectAttached: true);

    [Fact]
    public void LordConsidersArmyWhilePlayerInsideSettlement() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_army_on_consequence),
            playerIsLeader: false, expectAttached: true, insideSettlement: true);

    [Fact]
    public void ConversationGatheringLordTellsPlayerJoined() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.conversation_lord_tell_gathering_player_joined_on_consequence),
            playerIsLeader: false, expectAttached: false);

    [Fact]
    public void LordConsidersJoiningPlayerArmy() =>
        RunConversationTest(
            nameof(LordConversationsCampaignBehavior.lord_considers_joining_player_army_on_consequence),
            playerIsLeader: true, expectAttached: true);

    [Fact]
    public void PlayerLeavesArmyAfterAttack()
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
    public void PlayerLeavesArmyWhileRaiding()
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
    public void PlayerAbandonsArmyWhileRaiding()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        ArmyDisbandCostTests.SetMainParty(client, partyId);
        Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var Party);
        RegisterPlayer(client, "leaderhero", partyId);
        var influenceBefore = Party.LeaderHero.Clan.Influence;
        ClearMessages();

        client.Call(() => InvokeMethod(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_abandoning_on_consequence)));

        AssertLeftArmy(AllEnvironmentInstances, partyId, armyId);
        foreach (var instance in AllEnvironmentInstances)
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.Equal(influenceBefore - Campaign.Current.Models.DiplomacyModel.GetInfluenceCostOfAbandoningArmy(), party.LeaderHero.Clan.Influence);
        }
    }

    [Fact]
    public void PlayerKickedOutOfArmy()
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
    private void RunConversationTest(string methodName, bool playerIsLeader, bool expectAttached, bool insideSettlement = false)
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var (armyId, leaderPartyId) = SetupArmyWithMember(partyId);
        var heroPartyId = playerIsLeader ? partyId : leaderPartyId;
        MethodCallRecorder? menu = null;
        var harmony = new Harmony($"{nameof(ArmyDialogPatchesTests)}.{Guid.NewGuid():N}");
        try
        {
            if (insideSettlement)
            {
                menu = new MethodCallRecorder(Priority.First,
                    AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));
            }

            ArmyDisbandCostTests.SetMainParty(client, playerIsLeader ? leaderPartyId : partyId);

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(heroPartyId, out var heroParty));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                hero.PartyBelongedTo = heroParty;
                party.Army = null;
            });
            ClearMessages();

            client.Call(() =>
            {
                try
                {
                    Assert.True(client.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                    oneToOneConversationHero = hero;
                    if (insideSettlement)
                    {
                        Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                        party._currentSettlement = client.CreateRegisteredObject<Settlement>("settlement1"); //There is only one test, and that one uses party as mainparty
                    }
                    harmony.Patch(
                        AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.OneToOneConversationHero)),
                        prefix: new HarmonyMethod(AccessTools.Method(
                            typeof(ArmyDialogPatchesTests), nameof(GetOneToOneConversationHeroPrefix))));
                    menu?.Clear();
                    InvokeMethod(typeof(LordConversationsCampaignBehavior), methodName);
                }
                finally
                {
                    harmony.UnpatchAll(harmony.Id);
                    oneToOneConversationHero = null;
                }
            });

            AssertJoinedArmy(AllEnvironmentInstances, partyId, armyId, expectAttached);

            if (menu != null)
            {
                Assert.Single(menu.MenusFor(client), id => id == "army_wait_at_settlement");
            }
        }
        finally
        {
            menu?.Dispose();
        }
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

    private void RegisterPlayer(EnvironmentInstance client, string controllerId, string mobilePartyId)
    {
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            var player = new Player(controllerId, null, mobilePartyId, null, null);
            Assert.True(playerManager.AddPlayer(player));
            playerManager.TrySetPeer(player, client.NetPeer);
        });
    }
}