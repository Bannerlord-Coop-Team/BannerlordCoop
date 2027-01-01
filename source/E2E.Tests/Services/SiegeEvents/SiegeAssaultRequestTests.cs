using Common.Util;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

/// <summary>Exercises assault orders that reach the server after a change of camp leader.</summary>
public class SiegeAssaultRequestTests : SiegeTestBase
{
    public SiegeAssaultRequestTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true, true, SiegeAssaultDeniedReason.NotInCamp)]
    [InlineData(false, false, SiegeAssaultDeniedReason.NotCampLeader)]
    public void AssaultRequest_WhenLeadershipChangesBeforeOrderRuns_IsRejectedWithoutStartingAssault(
        bool leadAssault,
        bool formerLeaderLeftCamp,
        SiegeAssaultDeniedReason expectedReason)
    {
        var formerLeaderClient = Clients.First();
        var replacementLeaderClient = Clients.Skip(1).First();
        var (formerLeaderPartyId, replacementLeaderPartyId, settlementId) =
            StagePreparedTwoBesiegerSiege(formerLeaderClient, replacementLeaderClient);

        // Hold the former leader's click before it reaches the server so leadership changes first.
        InvokeAssaultMenuConsequence(formerLeaderClient, leadAssault, WithoutNetworkDelivery());
        var request = Assert.Single(
            formerLeaderClient.NetworkSentMessages.GetMessages<NetworkRequestSiegeAssault>());
        Assert.Equal(formerLeaderPartyId, request.PartyId);
        Assert.Equal(settlementId, request.SettlementId);

        SwitchCampLeaderOnServer(
            settlementId,
            formerLeaderPartyId,
            replacementLeaderPartyId,
            formerLeaderLeftCamp);
        ClearMessages();

        using var menus = new MethodCallRecorder(
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }),
            AccessTools.Method(typeof(MenuContext), nameof(MenuContext.SwitchToMenu), new[] { typeof(string) }));

        Server.Call(
            () => Server.SimulateMessage(formerLeaderClient.NetPeer, request),
            SiegeAssaultDisabledMethods);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeAssault>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeDefense>());
        var denial = Assert.Single(formerLeaderClient.InternalMessages.GetMessages<NetworkSiegeAssaultDenied>());
        Assert.Equal(expectedReason, denial.Reason);
        Assert.Single(formerLeaderClient.InternalMessages.GetMessages<ShowLocalizedInformation>());
        Assert.Empty(replacementLeaderClient.InternalMessages.GetMessages<NetworkSiegeAssaultDenied>());
        Assert.Empty(menus.CallsFor(formerLeaderClient));
        Assert.Empty(menus.CallsFor(replacementLeaderClient));
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var replacementLeader = Server.GetRegisteredObject<MobileParty>(replacementLeaderPartyId);
            Assert.Null(settlement.Party.MapEvent);
            Assert.Null(replacementLeader.MapEvent);
            Assert.Same(replacementLeader, settlement.SiegeEvent.BesiegerCamp.LeaderParty);
        });
        formerLeaderClient.Call(() =>
        {
            Assert.Equal("menu_siege_strategies", Campaign.Current.CurrentMenuContext?.GameMenu?.StringId);
            Assert.Null(PlayerEncounter.Current);
        });
    }

    [Fact]
    public void AssaultRequest_FromReplacementCampLeader_StartsAssault()
    {
        var formerLeaderClient = Clients.First();
        var replacementLeaderClient = Clients.Skip(1).First();
        var (formerLeaderPartyId, replacementLeaderPartyId, settlementId) =
            StagePreparedTwoBesiegerSiege(formerLeaderClient, replacementLeaderClient);

        SwitchCampLeaderOnServer(
            settlementId,
            formerLeaderPartyId,
            replacementLeaderPartyId,
            formerLeaderLeftCamp: true);
        ClearMessages();

        using var menus = new MethodCallRecorder(
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }),
            AccessTools.Method(typeof(MenuContext), nameof(MenuContext.SwitchToMenu), new[] { typeof(string) }));

        InvokeAssaultMenuConsequence(replacementLeaderClient, leadAssault: true, SiegeAssaultDisabledMethods);

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeAssault>());
        Assert.Equal(replacementLeaderPartyId, prompt.AttackerPartyId);
        Assert.Equal(settlementId, prompt.SettlementId);
        Assert.Empty(replacementLeaderClient.InternalMessages.GetMessages<NetworkSiegeAssaultDenied>());
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var replacementLeader = Server.GetRegisteredObject<MobileParty>(replacementLeaderPartyId);
            var assault = settlement.Party.MapEvent;
            Assert.NotNull(assault);
            Assert.True(assault.IsSiegeAssault);
            Assert.Same(replacementLeader.Party, assault.AttackerSide.LeaderParty);
        });
        replacementLeaderClient.Call(() =>
        {
            var settlement = replacementLeaderClient.GetRegisteredObject<Settlement>(settlementId);
            Assert.NotNull(settlement.Party.MapEvent);
            Assert.Same(settlement.Party.MapEvent, PlayerEncounter.Battle);
        });
        Assert.Equal(new[] { "assault_town" }, menus.MenusFor(replacementLeaderClient));
    }

    private (string FormerLeaderPartyId, string ReplacementLeaderPartyId, string SettlementId) StagePreparedTwoBesiegerSiege(
        EnvironmentInstance formerLeaderClient,
        EnvironmentInstance replacementLeaderClient)
    {
        var (_, formerLeaderPartyId) = CreatePlayerHeroParty("PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(formerLeaderClient, "PlayerOne");
        var (_, replacementLeaderPartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(replacementLeaderClient, "PlayerTwo");

        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var defenderClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        foreach (var client in Clients)
            client.Call(() => EnsurePreparationsEngineType());

        string? siegeEventId = null;
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var formerLeader = Server.GetRegisteredObject<MobileParty>(formerLeaderPartyId);
            CreateReplicableSiegeEvent(settlement, formerLeader);
            var preparations = new SiegeEvent.SiegeEngineConstructionProgress(EnsurePreparationsEngineType(), 1f, 100f);
            settlement.SiegeEvent.BesiegerCamp.SiegeEngines = new SiegeEvent.SiegeEnginesContainer(
                BattleSideEnum.Attacker, preparations);
            Assert.True(Server.ObjectManager.TryGetId(settlement.SiegeEvent, out siegeEventId));
            Assert.True(settlement.SiegeEvent.BesiegerCamp.IsPreparationComplete);

            var replacementLeader = Server.GetRegisteredObject<MobileParty>(replacementLeaderPartyId);
            var defenderClan = Server.GetRegisteredObject<Clan>(defenderClanId);
            using (new AllowedThread())
            {
                formerLeader.ActualClan.Id = new MBGUID(1);
                replacementLeader.ActualClan.Id = new MBGUID(2);
                defenderClan.Id = new MBGUID(3);
            }
            VillageHostileFactionStanceHelper.ApplyWarStance(formerLeader.MapFaction, defenderClan);
            VillageHostileFactionStanceHelper.ApplyWarStance(replacementLeader.MapFaction, defenderClan);
        }, SiegeAssaultDisabledMethods);
        Assert.NotNull(siegeEventId);

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                EnsureEncounterModel();
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                var town = instance.GetRegisteredObject<Town>(townId);
                var defenderClan = instance.GetRegisteredObject<Clan>(defenderClanId);
                var siegeEvent = instance.GetRegisteredObject<SiegeEvent>(siegeEventId!);
                var camp = siegeEvent.BesiegerCamp;
                var formerLeader = instance.GetRegisteredObject<MobileParty>(formerLeaderPartyId);
                var replacementLeader = instance.GetRegisteredObject<MobileParty>(replacementLeaderPartyId);

                using (new AllowedThread())
                {
                    settlement.SetSettlementComponent(town);
                    town._ownerClan = defenderClan;
                    settlement.SiegeEvent = siegeEvent;
                    camp._besiegerParties.Clear();
                    camp._besiegerParties.Add(formerLeader);
                    camp._besiegerParties.Add(replacementLeader);
                    formerLeader._besiegerCamp = camp;
                    replacementLeader._besiegerCamp = camp;
                    camp._leaderParty = formerLeader;
                    camp._faction = formerLeader.MapFaction;
                }
            });
        }

        ConfigureSiegeMenuClient(formerLeaderClient, formerLeaderPartyId);
        ConfigureSiegeMenuClient(replacementLeaderClient, replacementLeaderPartyId);
        ClearMessages();

        return (formerLeaderPartyId, replacementLeaderPartyId, settlementId);
    }

    private void SwitchCampLeaderOnServer(
        string settlementId,
        string formerLeaderPartyId,
        string replacementLeaderPartyId,
        bool formerLeaderLeftCamp)
    {
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var camp = settlement.SiegeEvent.BesiegerCamp;
            var formerLeader = Server.GetRegisteredObject<MobileParty>(formerLeaderPartyId);
            var replacementLeader = Server.GetRegisteredObject<MobileParty>(replacementLeaderPartyId);

            if (formerLeaderLeftCamp)
            {
                formerLeader._besiegerCamp = null;
                camp._besiegerParties.Remove(formerLeader);
            }

            camp._leaderParty = replacementLeader;
            camp._faction = replacementLeader.MapFaction;

            Assert.Same(replacementLeader, camp.LeaderParty);
            Assert.Equal(!formerLeaderLeftCamp, ReferenceEquals(formerLeader.BesiegerCamp, camp));
        });
    }

    private static void InvokeAssaultMenuConsequence(
        EnvironmentInstance client,
        bool leadAssault,
        IEnumerable<MethodBase> disabledMethods)
    {
        client.Call(() =>
        {
            if (leadAssault)
                SiegeEventCampaignBehavior.menu_siege_strategies_lead_assault_on_consequence(null);
            else
                SiegeEventCampaignBehavior.menu_order_an_assault_on_consequence(null);
        }, disabledMethods);
    }

    private static SiegeEngineType EnsurePreparationsEngineType()
    {
        const string preparationsId = "siege_assault_test_preparations";
        var existing = MBObjectManager.Instance.GetObject<SiegeEngineType>(preparationsId);
        if (existing != null) return existing;

        var preparationsType = ObjectHelper.SkipConstructor<SiegeEngineType>();
        using (new AllowedThread()) preparationsType.StringId = preparationsId;
        MBObjectManager.Instance.RegisterObject(preparationsType);
        return preparationsType;
    }
}
