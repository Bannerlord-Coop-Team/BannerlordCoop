using Common.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Server.Services.MobileParties.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.Barters;
using GameInterface.Services.Hideouts.Handlers;
using GameInterface.Services.Hideouts.Messages;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.Players;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Services.TroopRosters.Messages;
using GameInterface.Services.UI.Notifications.Messages;
using HarmonyLib;
using GameInterface.Services.Villages.Interfaces;
using Moq;
using SandBox.CampaignBehaviors;
using SandBox.Missions.MissionLogics.Hideout;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

public class HideoutMapEventTests : MapEventTestBase
{
    public HideoutMapEventTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void PlayerStartsHideoutBattle_BanditOccupantJoinsWithSinglePlayerInitializationBroadcast()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("hideout-attacker");
        string? attackerMapEventPartyId = null;
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            settlement.SetSettlementComponent(hideout);

            var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
            banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
            var banditParty = BanditPartyComponent.CreateBanditParty(
                "E2EHideoutDefender",
                banditClan,
                hideout,
                isBossParty: false,
                pt: null,
                new CampaignVec2(Vec2.Zero, true));

            banditParty.CurrentSettlement = settlement;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerParty.MapFaction, banditParty.MapFaction);

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = MockMapEventVisual();
            var broker = Server.Resolve<IMessageBroker>();
            var initializationBroadcasts = 0;
            var playerPartyWasBroadcast = false;
            void CountInitializationBroadcast(MessagePayload<MapEventInvolvedPartiesAdded> payload)
            {
                if (!ReferenceEquals(payload.What.MapEvent, mapEvent))
                    return;

                initializationBroadcasts++;
                playerPartyWasBroadcast |= payload.What.AddedParties.Any(
                    party => party.Party == playerParty.Party);
            }

            broker.Subscribe<MapEventInvolvedPartiesAdded>(CountInitializationBroadcast);
            try
            {
                mapEvent.Initialize(
                    playerParty.Party,
                    settlement.Party,
                    new HideoutEventComponent(mapEvent, isSendTroops: false));
            }
            finally
            {
                broker.Unsubscribe<MapEventInvolvedPartiesAdded>(CountInitializationBroadcast);
            }
            mapEvent.MapEventVisual = null;

            Assert.Same(settlement, banditParty.CurrentSettlement);
            Assert.Same(mapEvent.DefenderSide, banditParty.Party.MapEventSide);
            Assert.Equal(1, initializationBroadcasts);
            Assert.True(playerPartyWasBroadcast);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            var attackerMapEventParty = Assert.Single(
                mapEvent.AttackerSide.Parties,
                party => party.Party == playerParty.Party);
            Assert.True(Server.ObjectManager.TryGetId(attackerMapEventParty, out attackerMapEventPartyId));
        }, MapEventDisabledMethods);

        var involvedParties = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkAddInvolvedParties>(),
            message => message.MapEventId == mapEventId);
        Assert.Contains(attackerMapEventPartyId, involvedParties.MapEventPartyIds);
        var attackerRoster = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkUpdateMapEventParty>(),
            message => message.MapEventPartyId == attackerMapEventPartyId);
        Assert.NotEmpty(attackerRoster.FlattenedTroops);
    }

    [Fact]
    public void HourlyTickSettlement_InactivePlayerPartyDoesNotSpotHideout()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("inactive-hideout-spotter");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            playerParty.IsActive = false;
            playerParty.Position = new CampaignVec2(Vec2.Zero, true);

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement._position = new CampaignVec2(Vec2.Zero, true);
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            settlement.SetSettlementComponent(hideout);
            // A new hideout starts hidden, as Hideout.OnInit leaves an authored one (the spotted state
            // is on the settlement, which is constructed visible).
            hideout.OnInit();

            var requiredBanditParties = System.Math.Max(
                1,
                Campaign.Current.Models.BanditDensityModel.NumberOfMinimumBanditPartiesInAHideoutToInfestIt);
            for (var i = 0; i < requiredBanditParties; i++)
            {
                var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
                banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
                var banditParty = BanditPartyComponent.CreateBanditParty(
                    $"E2EInactiveSpotterBandit{i}",
                    banditClan,
                    hideout,
                    isBossParty: false,
                    pt: null,
                    new CampaignVec2(Vec2.Zero, true));
                banditParty.CurrentSettlement = settlement;
            }

            Assert.True(hideout.IsInfested);

            var behavior = new HideoutCampaignBehavior();
            behavior.HourlyTickSettlement(settlement);
            Assert.False(settlement.IsVisible);

            playerParty.IsActive = true;
            behavior.HourlyTickSettlement(settlement);
            Assert.True(settlement.IsVisible);
        });
    }

    [Fact]
    public void BanditEntersHideout_RevealsOnlyWhenPlayerPartyInSeeingRange()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("bandit-entry-spotter");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            playerParty.IsActive = true;
            playerParty.Position = new CampaignVec2(new Vec2(10000f, 10000f), true);

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement._position = new CampaignVec2(Vec2.Zero, true);
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            settlement.SetSettlementComponent(hideout);
            hideout.OnInit();

            var requiredBanditParties = System.Math.Max(
                1,
                Campaign.Current.Models.BanditDensityModel.NumberOfMinimumBanditPartiesInAHideoutToInfestIt);
            MobileParty banditParty = null!;
            for (var i = 0; i < requiredBanditParties; i++)
            {
                var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
                banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
                banditParty = BanditPartyComponent.CreateBanditParty(
                    $"E2EBanditEntrySpotter{i}",
                    banditClan,
                    hideout,
                    isBossParty: false,
                    pt: null,
                    new CampaignVec2(Vec2.Zero, true));
                banditParty.CurrentSettlement = settlement;
            }
            Assert.True(hideout.IsInfested);

            var gameStarted = Campaign.Current.GameStarted;
            Campaign.Current.GameStarted = true;
            try
            {
                var behavior = new BanditSpawnCampaignBehavior();

                // The server reads every active party as visible, so a distant player must not reveal it.
                behavior.OnSettlementEntered(banditParty, settlement, null);
                Assert.False(settlement.IsVisible);

                playerParty.Position = new CampaignVec2(Vec2.Zero, true);
                behavior.OnSettlementEntered(banditParty, settlement, null);
                Assert.True(settlement.IsVisible);
            }
            finally
            {
                Campaign.Current.GameStarted = gameStarted;
            }
        });
    }

    [Fact]
    public void ConsequenceRequests_ApplyMissionPreparationCooldownAndClearRewardsOnServer()
    {
        const string controllerId = "hideout-consequences";
        var (playerHeroId, playerPartyId) = CreatePlayerHeroParty(controllerId);
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);

        string? notableId = null;
        string? settlementId = null;
        string? banditTroopId = null;
        var banditParties = new List<(string PartyId, int TroopCount)>();
        var initialBanditCount = 0;
        var maximumMissionBandits = 0;
        var expectedNotableRelation = 0;
        var expectedNextAttackTime = CampaignTime.Zero;

        Server.Call(() =>
        {
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[]
            {
                new HideoutCampaignBehavior(),
            }));

            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            playerParty.IsActive = true;

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement._position = new CampaignVec2(Vec2.Zero, true);
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            settlement.SetSettlementComponent(hideout);
            playerParty.CurrentSettlement = settlement;
            hideout._nextPossibleAttackTime = new CampaignTime(-1);

            var model = Campaign.Current.Models.BanditDensityModel;
            maximumMissionBandits =
                model.NumberOfMaximumTroopCountForFirstFightInHideout +
                model.NumberOfMaximumTroopCountForBossFightInHideout;
            var requiredBanditParties = System.Math.Max(
                1,
                model.NumberOfMinimumBanditPartiesInAHideoutToInfestIt);
            var banditTroop = GameObjectCreator.CreateInitializedObject<CharacterObject>();
            Assert.True(Server.ObjectManager.TryGetId(banditTroop, out banditTroopId));

            for (var i = 0; i < requiredBanditParties; i++)
            {
                var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
                banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
                var banditParty = BanditPartyComponent.CreateBanditParty(
                    $"E2EHideoutConsequenceBandit{i}",
                    banditClan,
                    hideout,
                    isBossParty: false,
                    pt: null,
                    new CampaignVec2(Vec2.Zero, true));
                banditParty.CurrentSettlement = settlement;
                var troopCount = i == 0 ? maximumMissionBandits + 5 : 1;
                banditParty.MemberRoster.AddToCounts(banditTroop, troopCount);
                Assert.True(Server.ObjectManager.TryGetId(banditParty, out var banditPartyId));
                banditParties.Add((banditPartyId, troopCount));
            }

            Assert.True(hideout.IsInfested);
            Assert.True(hideout.NextPossibleAttackTime.IsPast);
            initialBanditCount = settlement.Parties
                .Where(party => party.IsBandit)
                .Sum(party => party.MemberRoster.TotalHealthyCount);
            expectedNextAttackTime = CampaignTime.Now + Campaign.Current.Models.HideoutModel.HideoutHiddenDuration;
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));

            var villageSettlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            villageSettlement._position = new CampaignVec2(Vec2.Zero, true);
            villageSettlement.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Village>());
            Campaign.Current._villages.Add(villageSettlement.Village);
            var notable = GameObjectCreator.CreateInitializedObject<Hero>();
            notable.Occupation = Occupation.Artisan;
            villageSettlement.AddHeroWithoutParty(notable);
            Assert.True(notable.IsNotable);
            Assert.Contains(notable, villageSettlement.Notables);
            Assert.Contains(villageSettlement.Village, Campaign.Current.AllVillages);
            Assert.True(Server.ObjectManager.TryGetId(notable, out notableId));
        });

        TestEnvironment.FlushCoalescer();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.Same(settlement, playerParty.CurrentSettlement);
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(banditTroopId!, out var banditTroop));

            foreach (var (banditPartyId, troopCount) in banditParties)
            {
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(banditPartyId, out var banditParty));
                banditParty.SetCurrentSettlementDirectly(settlement);
                if (!settlement._partiesCache.Contains(banditParty))
                    settlement._partiesCache.Add(banditParty);
                Assert.Equal(troopCount, banditParty.MemberRoster.GetTroopCount(banditTroop));
            }

            int GetBanditCount() => settlement.Parties
                .Where(party => party.IsBandit)
                .Sum(party => party.MemberRoster.TotalHealthyCount);

            Assert.True(initialBanditCount > maximumMissionBandits);
            Assert.Equal(initialBanditCount, GetBanditCount());

            using (new BarterPlayerContext(playerHero, playerParty))
                new HideoutCampaignBehavior().ArrangeHideoutTroopCountsForMission();

            Assert.Equal(initialBanditCount, GetBanditCount());
        });

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            client.NetPeer,
            new NetworkHideoutCampaignConsequenceRequested(
                settlementId!,
                HideoutCampaignConsequence.SetAttackCooldown)));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.Equal(expectedNextAttackTime, settlement.Hideout.NextPossibleAttackTime);
            Assert.Equal(
                initialBanditCount,
                settlement.Parties.Where(party => party.IsBandit).Sum(party => party.MemberRoster.TotalHealthyCount));
            settlement.Hideout._nextPossibleAttackTime = new CampaignTime(-1);
        });

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(banditTroopId!, out var banditTroop));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(banditParties[0].PartyId, out var firstBanditParty));
            using (new AllowedThread())
            {
                settlement.Hideout._nextPossibleAttackTime = new CampaignTime(-1);
                firstBanditParty.MemberRoster.AddToCounts(banditTroop, 1);
            }
        });

        SetHideoutPreparationTimeout(client, TimeSpan.FromMilliseconds(100));
        Server.NetworkSentMessages.Clear();
        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            using (new BarterPlayerContext(playerHero, playerParty))
                Assert.False(client.Resolve<HideoutCampaignConsequencesHandler>()
                    .RequestMissionPreparationBlocking(settlement, isDirectAssault: false));
            Assert.Equal(
                maximumMissionBandits + 1,
                settlement.Parties.Where(party => party.IsBandit)
                    .Sum(party => party.MemberRoster.TotalHealthyCount));
            Assert.True(settlement.Hideout.NextPossibleAttackTime.IsPast);
        }, new[] { AccessTools.Method(typeof(HideoutCampaignBehavior), "OnTroopRosterManageDone") });

        var failedAttemptRequests = client.NetworkSentMessages
            .GetMessages<NetworkHideoutCampaignConsequenceRequested>()
            .ToList();
        Assert.Single(
            failedAttemptRequests,
            message => message.Consequence == HideoutCampaignConsequence.PrepareMission);
        Assert.DoesNotContain(
            failedAttemptRequests,
            message => message.Consequence == HideoutCampaignConsequence.SetAttackCooldown);

        var preparationMessages = Server.NetworkSentMessages.Messages;
        var preparationReplyIndex = preparationMessages.FindIndex(
            message => message is NetworkHideoutCampaignConsequenceResolved);
        var finalRosterDeltaIndex = preparationMessages.FindLastIndex(
            message => message is NetworkTroopRosterElementBatch);
        Assert.True(finalRosterDeltaIndex >= 0);
        Assert.True(finalRosterDeltaIndex < preparationReplyIndex);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.True(settlement.Hideout.NextPossibleAttackTime.IsPast);
            Assert.Equal(
                maximumMissionBandits,
                settlement.Parties.Where(party => party.IsBandit).Sum(party => party.MemberRoster.TotalHealthyCount));
        });

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(banditTroopId!, out var banditTroop));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(banditParties[0].PartyId, out var firstBanditParty));
            using (new AllowedThread())
                firstBanditParty.MemberRoster.AddToCounts(banditTroop, -1);
            Campaign.Current.MapTimeTracker.Tick(CampaignTime.SecondsInMinute * CampaignTime.MinutesInHour);
            Assert.Equal(
                maximumMissionBandits,
                settlement.Parties.Where(party => party.IsBandit)
                    .Sum(party => party.MemberRoster.TotalHealthyCount));
        });

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            using (new BarterPlayerContext(playerHero, playerParty))
                Assert.True(client.Resolve<HideoutCampaignConsequencesHandler>()
                    .RequestMissionPreparationBlocking(settlement, isDirectAssault: false));
            Assert.Equal(expectedNextAttackTime, settlement.Hideout.NextPossibleAttackTime);
        }, new[] { AccessTools.Method(typeof(HideoutCampaignBehavior), "OnTroopRosterManageDone") });

        var successfulAttemptRequests = client.NetworkSentMessages
            .GetMessages<NetworkHideoutCampaignConsequenceRequested>()
            .ToList();
        Assert.Equal(
            2,
            successfulAttemptRequests.Count(
                message => message.Consequence == HideoutCampaignConsequence.PrepareMission));
        Assert.Single(
            successfulAttemptRequests,
            message => message.Consequence == HideoutCampaignConsequence.SetAttackCooldown);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.Equal(expectedNextAttackTime, settlement.Hideout.NextPossibleAttackTime);
            Assert.Equal(
                maximumMissionBandits,
                settlement.Parties.Where(party => party.IsBandit).Sum(party => party.MemberRoster.TotalHealthyCount));

            foreach (var banditParty in settlement.Parties.Where(party => party.IsBandit).ToList())
                banditParty.CurrentSettlement = null;

            Assert.DoesNotContain(settlement.Parties, party => party.IsBandit);
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(client.NetPeer, out var registeredPlayer));
            Assert.Equal(playerHeroId, registeredPlayer.HeroId);
            Assert.Equal(playerPartyId, registeredPlayer.MobilePartyId);
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.Same(settlement, playerParty.CurrentSettlement);
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(notableId!, out var notable));
            expectedNotableRelation = playerHero.GetRelation(notable) + 2;

            Server.Resolve<IMessageBroker>().Publish(
                client.NetPeer,
                new NetworkHideoutCampaignConsequenceRequested(
                    settlementId!,
                    HideoutCampaignConsequence.GrantClearRewards));
        });

        foreach (var connectedClient in Clients)
        {
            connectedClient.Call(() =>
            {
                Assert.True(connectedClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.True(connectedClient.ObjectManager.TryGetObject<Hero>(notableId!, out var notable));
                Assert.Equal(expectedNotableRelation, playerHero.GetRelation(notable));
            });
        }
    }

    [Fact]
    public void DirectAssaultPreparation_ReachesTwentyFiveDefendersBeforeReplying()
    {
        const string controllerId = "hideout-direct-assault";
        var (playerHeroId, playerPartyId) = CreatePlayerHeroParty(controllerId);
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);

        string? settlementId = null;
        string? banditTroopId = null;
        var banditParties = new List<string>();
        var expectedNextAttackTime = CampaignTime.Zero;

        Server.Call(() =>
        {
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[]
            {
                new HideoutCampaignBehavior(),
            }));

            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            playerParty.IsActive = true;

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement._position = new CampaignVec2(Vec2.Zero, true);
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            settlement.SetSettlementComponent(hideout);
            playerParty.CurrentSettlement = settlement;
            hideout._nextPossibleAttackTime = new CampaignTime(-1);

            var banditCulture = GameObjectCreator.CreateInitializedObject<CultureObject>();
            var banditTroop = GameObjectCreator.CreateInitializedObject<CharacterObject>();
            banditTroop.Culture = banditCulture;
            banditCulture.BanditBandit = banditTroop;
            Assert.True(Server.ObjectManager.TryGetId(banditTroop, out banditTroopId));

            var requiredBanditParties = System.Math.Max(
                1,
                Campaign.Current.Models.BanditDensityModel.NumberOfMinimumBanditPartiesInAHideoutToInfestIt);
            for (var i = 0; i < requiredBanditParties; i++)
            {
                var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
                banditClan.Culture = banditCulture;
                var banditParty = BanditPartyComponent.CreateBanditParty(
                    $"E2EDirectAssaultBandit{i}",
                    banditClan,
                    hideout,
                    isBossParty: false,
                    pt: null,
                    new CampaignVec2(Vec2.Zero, true));
                banditParty.CurrentSettlement = settlement;
                banditParty.MemberRoster.AddToCounts(banditTroop, 1);
                Assert.True(Server.ObjectManager.TryGetId(banditParty, out var banditPartyId));
                banditParties.Add(banditPartyId);
            }

            Assert.True(hideout.IsInfested);
            Assert.True(hideout.NextPossibleAttackTime.IsPast);
            expectedNextAttackTime = CampaignTime.Now + Campaign.Current.Models.HideoutModel.HideoutHiddenDuration;
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));
        });

        TestEnvironment.FlushCoalescer();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(banditTroopId!, out var banditTroop));

            foreach (var banditPartyId in banditParties)
            {
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(banditPartyId, out var banditParty));
                banditParty.SetCurrentSettlementDirectly(settlement);
                if (!settlement._partiesCache.Contains(banditParty))
                    settlement._partiesCache.Add(banditParty);
                Assert.Equal(1, banditParty.MemberRoster.GetTroopCount(banditTroop));
            }

            Assert.True(
                settlement.Parties.Where(party => party.IsBandit)
                    .Sum(party => party.MemberRoster.TotalHealthyCount) < 25);
        });

        Server.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            using (new BarterPlayerContext(playerHero, playerParty))
                Assert.True(client.Resolve<HideoutCampaignConsequencesHandler>()
                    .RequestMissionPreparationBlocking(settlement, isDirectAssault: true));
            Assert.Equal(
                25,
                settlement.Parties.Where(party => party.IsBandit)
                    .Sum(party => party.MemberRoster.TotalHealthyCount));
        }, new[] { AccessTools.Method(typeof(HideoutCampaignBehavior), "OnTroopRosterManageDone") });

        var requests = client.NetworkSentMessages
            .GetMessages<NetworkHideoutCampaignConsequenceRequested>()
            .ToList();
        var request = Assert.Single(
            requests,
            message => message.Consequence == HideoutCampaignConsequence.PrepareDirectAssaultMission);
        var cooldownRequest = Assert.Single(
            requests,
            message => message.Consequence == HideoutCampaignConsequence.SetAttackCooldown);
        var replies = Server.NetworkSentMessages
            .GetMessages<NetworkHideoutCampaignConsequenceResolved>()
            .ToList();
        var reply = Assert.Single(replies, message => message.RequestId == request.RequestId);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.True(reply.Accepted);
        Assert.Equal(25, reply.ExpectedHealthyDefenderCount);
        Assert.True(Assert.Single(replies, message => message.RequestId == cooldownRequest.RequestId).Accepted);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId!, out var settlement));
            Assert.Equal(expectedNextAttackTime, settlement.Hideout.NextPossibleAttackTime);
            Assert.Equal(
                25,
                settlement.Parties.Where(party => party.IsBandit)
                    .Sum(party => party.MemberRoster.TotalHealthyCount));
        });

        var messages = Server.NetworkSentMessages.Messages;
        var replyIndex = messages.FindIndex(message => message is NetworkHideoutCampaignConsequenceResolved);
        var finalRosterDeltaIndex = messages.FindLastIndex(message => message is NetworkTroopRosterElementBatch);
        Assert.True(finalRosterDeltaIndex >= 0);
        Assert.True(finalRosterDeltaIndex < replyIndex);
    }

    [Fact]
    public void HideoutSendTroops_ClientReceivesSendTroopsMode()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("hideout-send-troops");
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Hideout>());

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = MockMapEventVisual();
            mapEvent.Initialize(
                playerParty.Party,
                settlement.Party,
                new HideoutEventComponent(mapEvent, isSendTroops: true));
            mapEvent.MapEventVisual = null;

            if (!Campaign.Current.MapEventManager.MapEvents.Contains(mapEvent))
                Campaign.Current.MapEventManager.OnMapEventCreated(mapEvent);

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));
                var component = Assert.IsType<HideoutEventComponent>(mapEvent.Component);
                Assert.True(component.IsSendTroops);
            }, MapEventDisabledMethods);
        }
    }

    [Fact]
    public void PlayerLeavesHideout_ServerClearsSettlementAndMapEvent()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("hideout-leaver");
        var requester = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(requester, "hideout-leaver");
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Hideout>());
            EnterSettlementAction.ApplyForParty(playerParty, settlement);

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = MockMapEventVisual();
            mapEvent.Initialize(
                playerParty.Party,
                settlement.Party,
                new HideoutEventComponent(mapEvent, isSendTroops: false));
            mapEvent.MapEventVisual = null;

            if (!Campaign.Current.MapEventManager.MapEvents.Contains(mapEvent))
                Campaign.Current.MapEventManager.OnMapEventCreated(mapEvent);

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.Same(settlement, playerParty.CurrentSettlement);
            Assert.Same(mapEvent, playerParty.MapEvent);
        }, MapEventDisabledMethods);

        Server.Call(() =>
        {
            Server.Resolve<IMessageBroker>().Publish(
                requester.NetPeer,
                new NetworkRequestEndSettlementEncounter(
                    Server.GetHandle<MobileParty>(playerPartyId)));
        }, MapEventDisabledMethods);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.Null(playerParty.CurrentSettlement);
            Assert.Null(playerParty.MapEvent);
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out _));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void JoinedPlayerLeavesHideout_ServerRemovesOnlyJoinedParty()
    {
        var (_, leaderPartyId) = CreatePlayerHeroParty("hideout-leader");
        var (_, joinedPartyId) = CreatePlayerHeroParty("hideout-joiner");
        var requester = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(requester, "hideout-joiner");
        TestEnvironment.ConnectRegisteredPlayer(Clients.Last(), "hideout-leader");
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinedPartyId, out var joinedParty));

            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Hideout>());
            EnterSettlementAction.ApplyForParty(leaderParty, settlement);
            EnterSettlementAction.ApplyForParty(joinedParty, settlement);

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = MockMapEventVisual();
            mapEvent.Initialize(
                leaderParty.Party,
                settlement.Party,
                new HideoutEventComponent(mapEvent, isSendTroops: false));
            joinedParty.Party.MapEventSide = mapEvent.AttackerSide;
            mapEvent.MapEventVisual = null;

            if (!Campaign.Current.MapEventManager.MapEvents.Contains(mapEvent))
                Campaign.Current.MapEventManager.OnMapEventCreated(mapEvent);

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.Same(mapEvent, joinedParty.MapEvent);
        }, MapEventDisabledMethods);

        Server.Call(() =>
        {
            Server.Resolve<IMessageBroker>().Publish(
                requester.NetPeer,
                new NetworkRequestEndSettlementEncounter(
                    Server.GetHandle<MobileParty>(joinedPartyId)));
        }, MapEventDisabledMethods);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinedPartyId, out var joinedParty));
            Assert.Null(joinedParty.CurrentSettlement);
            Assert.Null(joinedParty.MapEvent);
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));
            Assert.Same(mapEvent, leaderParty.MapEvent);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void LeaderLeavesSharedHideout_LastPlayerKeepsRaidAndCanFinishLeaving()
    {
        var raid = CreateSharedHideout();
        var clients = Clients.ToArray();

        Server.SimulateMessage(clients[0].NetPeer, new NetworkRequestEndSettlementEncounter(
            Server.GetHandle<MobileParty>(raid.LeaderPartyId)));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.Null(leader.MapEvent);
            Assert.Null(leader.CurrentSettlement);
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.Same(mapEvent, joiner.MapEvent);
            Assert.Same(joiner.Party, mapEvent.AttackerSide.LeaderParty);
        });

        Server.SimulateMessage(clients[1].NetPeer, new NetworkRequestEndSettlementEncounter(
            Server.GetHandle<MobileParty>(raid.JoinerPartyId)));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.Null(joiner.MapEvent);
            Assert.Null(joiner.CurrentSettlement);
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out _));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalizeRequestInSharedHideout_RemovesOnlyRequesterAndIgnoresReplay(bool leaderLeaves)
    {
        var raid = CreateSharedHideout();
        var client = leaderLeaves ? Clients.First() : Clients.Last();
        var request = new NetworkMapEventFinalizeAttempted(raid.MapEventId);
        Server.Call(() => Server.Resolve<IBattleHostRegistry>().Set(raid.MapEventId,
            new BattleHostAssignment("shared-hideout-leader", new[] { "shared-hideout-joiner" })));

        Server.SimulateMessage(client.NetPeer, request);
        Server.SimulateMessage(client.NetPeer, request);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                leaderLeaves ? raid.LeaderPartyId : raid.JoinerPartyId, out var leavingParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                leaderLeaves ? raid.JoinerPartyId : raid.LeaderPartyId, out var remainingParty));
            Assert.Null(leavingParty.MapEvent);
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.False(mapEvent.IsFinalized);
            Assert.Same(mapEvent, remainingParty.MapEvent);
            Assert.Same(remainingParty.Party, mapEvent.AttackerSide.LeaderParty);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeaderDisconnectsFromSharedHideout_LastConnectedPlayerCanFinishLeaving(bool missionExit)
    {
        var raid = CreateSharedHideout();
        Server.SimulateMessage(this, new PlayerDisconnected(Clients.First().NetPeer, default));
        Server.PumpGameThread();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.False(mapEvent.IsFinalized);
            Assert.Same(mapEvent, leader.MapEvent);
            Assert.Same(mapEvent, joiner.MapEvent);
            Assert.True(leader.IsActive);
            Assert.True(joiner.IsActive);
        });

        if (missionExit)
            Server.SimulateMessage(Clients.Last().NetPeer, new NetworkMapEventFinalizeAttempted(raid.MapEventId));
        else
            Server.SimulateMessage(Clients.Last().NetPeer, new NetworkRequestEndSettlementEncounter(
                Server.GetHandle<MobileParty>(raid.JoinerPartyId)));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.Null(leader.MapEvent);
            Assert.Null(joiner.MapEvent);
            Assert.False(leader.IsActive);
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out _));
        });
    }

    [Fact]
    public void AlreadyCommittedHideoutResults_AreNotRebroadcastOrAppliedAgain()
    {
        var raid = CreateSharedHideout();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            mapEvent._mapEventResultsApplied = true;
            mapEvent.AttackerSide.Parties[0].PlunderedGold = 500;
            Server.Resolve<IMessageBroker>().Publish(this, new CommitMapEventResults(mapEvent));
            Assert.Equal(500, mapEvent.AttackerSide.Parties[0].PlunderedGold);
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
    }

    [Fact]
    public void SendTroopsFailureLeave_ServerEndsRaidAndTakesPartyOutOfHideout()
    {
        var raid = CreateSharedHideout(joinerJoinsBattle: false, isSendTroops: true);
        var client = Clients.First();
        EnterHideoutBattleEncounter(client, raid.LeaderPartyId, raid.SettlementId, PlayerEncounterState.Wait);
        Server.NetworkSentMessages.Clear();

        // Starts from the native menu, so the client-side routing is covered too.
        client.Call(() => new HideoutCampaignBehavior().hideout_send_troops_result_failure_consequence(null),
            MapEventDisabledMethods);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.Null(leader.CurrentSettlement);
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out _));
            // A failed raid doesnt clear the hideout, so the other party stays inside.
            Assert.Same(settlement, joiner.CurrentSettlement);
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkNotifyCleanHideoutRelations>());
        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(MobileParty.MainParty.CurrentSettlement);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SendTroopsNoWinner_ServerSetsTheHideoutCooldownForEveryone()
    {
        var raid = CreateSharedHideout(joinerJoinsBattle: false, isSendTroops: true);
        var expectedAttackTime = CampaignTime.Zero;
        Server.Call(() =>
        {
            // The server applies hideout consequences through the native behavior.
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[]
            {
                new HideoutCampaignBehavior(),
            }));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            InfestHideout(settlement, "SendTroopsCooldownBandits");
            settlement.Hideout._nextPossibleAttackTime = new CampaignTime(-1);
            expectedAttackTime = CampaignTime.Now + Campaign.Current.Models.HideoutModel.HideoutHiddenDuration;
            Assert.True(settlement.Hideout.IsInfested);
        }, MapEventDisabledMethods);
        var client = Clients.First();
        EnterHideoutBattleEncounter(client, raid.LeaderPartyId, raid.SettlementId, PlayerEncounterState.Wait);

        // Native sets the cooldown from the no-winner branch while the send troops raid waits.
        client.Call(() => PlayerEncounter.Current._mapEvent.Component.UpdatePlayerEncounterState(null, out _, out _),
            MapEventDisabledMethods);
        Server.PumpGameThread();
        client.PumpGameThread();

        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
                Assert.Equal(expectedAttackTime, settlement.Hideout.NextPossibleAttackTime);
            });
    }

    [Fact]
    public void SendTroopsSuccess_ClearsHideoutAndLeaveTakesThePartyToTheGate()
    {
        var raid = CreateSharedHideout(joinerJoinsBattle: false, isSendTroops: true);
        var client = Clients.First();
        EnterHideoutBattleEncounter(client, raid.LeaderPartyId, raid.SettlementId, PlayerEncounterState.Wait);
        Server.NetworkSentMessages.Clear();

        client.Call(() => new HideoutCampaignBehavior().hideout_send_troops_result_success_on_init(null),
            MapEventDisabledMethods);
        Server.PumpGameThread();
        client.PumpGameThread();
        // The server destroyed the event, and the map tick has no loot to resume, so the success menu waits for Leave.
        client.Call(() =>
        {
            var encounter = PlayerEncounter.Current;
            Assert.DoesNotContain(encounter._mapEvent, Campaign.Current.MapEventManager.MapEvents);
            TickMapOnce();
            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.Equal(PlayerEncounterState.End, encounter.EncounterState);
        }, MapTickDisabledMethods);
        client.Call(() => new HideoutCampaignBehavior().hideout_send_troops_result_success_consequence(null),
            MapEventDisabledMethods);
        Server.PumpGameThread();
        client.PumpGameThread();

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
        AssertHideoutClearedEverywhere(raid.SettlementId, raid.LeaderPartyId, raid.JoinerPartyId);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyCleanHideoutRelations>());
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Assert.Null(PlayerEncounter.Current);
            Assert.Equal(settlement.GatePosition, MobileParty.MainParty.Position);
            Assert.Equal(AiBehavior.Hold, MobileParty.MainParty.DefaultBehavior);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void VictoriousHideout_FinalizesNativeComponentWithAttackerContextAndRestoresDedicatedServer()
    {
        var raid = CreateSharedHideout();
        var completedState = HideoutEventComponent.HideoutBattleEndState.None;
        var winnerSide = BattleSideEnum.None;
        Server.Call(() => CampaignEvents.OnHideoutBattleCompletedEvent.AddNonSerializedListener(this,
            (side, _, state) => { winnerSide = side; completedState = state; }));

        FinalizeVictoriousHideout(raid.MapEventId);

        Assert.Equal(BattleSideEnum.Attacker, winnerSide);
        Assert.Equal(HideoutEventComponent.HideoutBattleEndState.Victory, completedState);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            Assert.Equal(settlement.GatePosition, leader.Position);
            Assert.Equal(AiBehavior.Hold, leader.DefaultBehavior);
        });
        AssertHideoutClearedEverywhere(raid.SettlementId, raid.LeaderPartyId, raid.JoinerPartyId);
    }

    [Fact]
    public void VictoriousHideout_AttachedArmyMemberLeavesWithLeaderInsteadOfHoldingAtGate()
    {
        var raid = CreateSharedHideout();
        var joinerPosition = new CampaignVec2(new Vec2(7f, 7f), true);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            joiner.Army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leader, Army.ArmyTypes.Raider);
            joiner.AttachedTo = leader;
            joiner.Position = joinerPosition;
        }, MapEventDisabledMethods);

        FinalizeVictoriousHideout(raid.MapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.Equal(joinerPosition, joiner.Position);
        });
        AssertHideoutClearedEverywhere(raid.SettlementId, raid.LeaderPartyId, raid.JoinerPartyId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedHideoutClearRewards_OnlyVictoriousParticipantsReceiveRelationsOnce(bool attackersWon)
    {
        var raid = CreateSharedHideout();
        var (outsiderHeroId, _) = CreatePlayerHeroParty("hideout-outsider");
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var initialRelations = new Dictionary<string, float>();

        var disabledMethods = MapEventDisabledMethods.Append(
            AccessTools.Method(typeof(MapEventResultsHandler), "Handle_CommitMapEventResults")).ToArray();
        Server.Call(() =>
        {
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[]
            {
                new HideoutCampaignBehavior(),
            }));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(notableId, out var notable));

            InfestHideout(settlement, "SurvivingHideoutBandits");
            settlement.IsVisible = true;
            Assert.True(settlement.Hideout.IsInfested);

            var village = GameObjectCreator.CreateInitializedObject<Settlement>();
            village._position = settlement.Position;
            village.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Village>());
            Campaign.Current._villages.Add(village.Village);
            notable.Occupation = Occupation.Artisan;
            village.AddHeroWithoutParty(notable);

            foreach (var heroId in new[] { raid.LeaderHeroId, raid.JoinerHeroId, outsiderHeroId })
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                initialRelations[heroId] = hero.GetRelation(notable);
            }

            mapEvent._battleState = attackersWon ? BattleState.AttackerVictory : BattleState.DefenderVictory;
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new CommitMapEventResults(mapEvent));
            foreach (var party in mapEvent.AttackerSide.Parties.ToArray())
                party.Party.MapEventSide = null;
            Campaign.Current.MainParty = null;
            broker.Publish(this, new MapEventFinalized(mapEvent));
            broker.Publish(this, new CommitMapEventResults(mapEvent));
            broker.Publish(this, new MapEventFinalized(mapEvent));
            Assert.Null(Campaign.Current.MainParty);
        }, disabledMethods);

        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
                Assert.Equal(!attackersWon, settlement.Hideout.IsInfested);
                Assert.Equal(!attackersWon, settlement.IsVisible);
                if (attackersWon)
                {
                    settlement.Party.UpdateVisibilityAndInspected(settlement.Position);
                    Assert.False(settlement.IsVisible);
                    Assert.Empty(settlement.Parties);
                }
                foreach (var partyId in new[] { raid.LeaderPartyId, raid.JoinerPartyId })
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                    Assert.Equal(attackersWon ? null : settlement, party.CurrentSettlement);
                }
            });

        var request = new NetworkHideoutCampaignConsequenceRequested(
            raid.SettlementId, HideoutCampaignConsequence.GrantClearRewards);
        foreach (var client in Clients)
        {
            Server.SimulateMessage(client.NetPeer, request);
            Server.SimulateMessage(client.NetPeer, request);
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            foreach (var heroId in initialRelations.Keys)
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                var reward = attackersWon && heroId != outsiderHeroId ? 2 : 0;
                Assert.Equal(initialRelations[heroId] + reward, hero.GetRelation(notable));
            }
        });
    }

    [Theory]
    [InlineData(PlayerEncounterState.Wait, false)]
    [InlineData(PlayerEncounterState.ApplyResults, false)]
    [InlineData(PlayerEncounterState.ApplyResults, true)]
    public void VictoriousSharedHideout_ServerClearKeepsEachWinnersStagedLoot(
        PlayerEncounterState startState, bool emptyLoot)
    {
        var raid = CreateSharedHideout();
        var clients = Clients.ToArray();
        var partyIds = new[] { raid.LeaderPartyId, raid.JoinerPartyId };
        for (var index = 0; index < clients.Length; index++)
            EnterHideoutBattleEncounter(clients[index], partyIds[index], raid.SettlementId, startState);
        var lootItemId = CreateHideoutLootItem();
        var prisonerId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(lootItemId, out var lootItem));
            mapEvent._battleState = BattleState.AttackerVictory;
            mapEvent._mapEventResultsApplied = true;
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new CommitMapEventResults(mapEvent));

            // Each winner gets its own loot before the finalize clears the hideout and destroys the map event.
            for (var index = 0; index < clients.Length; index++)
                SendHideoutLoot(mapEvent, clients[index], partyIds[index], emptyLoot ? null : lootItem, index + 2,
                    emptyLoot ? null : prisonerId);
            broker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out _));
        });

        for (var index = 0; index < clients.Length; index++)
        {
            var client = clients[index];
            var expectedLoot = emptyLoot ? 0 : index + 2;
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
                Assert.Empty(settlement.Parties);
                Assert.False(client.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out _));

                var encounter = PlayerEncounter.Current;
                Assert.NotNull(encounter);
                Assert.Equal(PlayerEncounterState.CaptureHeroes, encounter.EncounterState);
                Assert.Equal(expectedLoot, encounter.RosterToReceiveLootItems.Sum(item => item.Amount));
                Assert.Equal(emptyLoot ? 0 : 1, encounter.RosterToReceiveLootPrisoners.TotalManCount);
                Assert.Null(MobileParty.MainParty.CurrentSettlement);
                Assert.Equal(settlement.GatePosition, MobileParty.MainParty.Position);
                Assert.Equal(AiBehavior.Hold, MobileParty.MainParty.DefaultBehavior);
            }, MapEventDisabledMethods);
        }

        foreach (var client in clients.Reverse())
        {
            CollectHideoutResultsFromMap(client, hasWaitingMenu: client == clients.Last(), hasLoot: !emptyLoot);
            // Holding keeps the party from walking back into the cleared hideout after the loot.
            client.Call(() => Assert.Equal(AiBehavior.Hold, MobileParty.MainParty.DefaultBehavior), MapEventDisabledMethods);
        }
    }

    [Fact]
    public void OtherPartyLeave_DoesNotMoveWinnerHoldingHideoutResults()
    {
        var raid = CreateSharedHideout();
        var client = Clients.First();
        EnterHideoutBattleEncounter(client, raid.LeaderPartyId, raid.SettlementId, PlayerEncounterState.Wait);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            SendHideoutLoot(mapEvent, client, raid.LeaderPartyId, lootItem: null, amount: 0, prisonerId: null);
            LeaveSettlementAction.ApplyForParty(joiner);
        }, MapEventDisabledMethods);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var joiner));
            Assert.Null(joiner.CurrentSettlement);
            Assert.Equal(PlayerEncounterState.CaptureHeroes, PlayerEncounter.Current?.EncounterState);
            Assert.Same(settlement, MobileParty.MainParty.CurrentSettlement);
            Assert.Equal(EnteredHideoutPosition, MobileParty.MainParty.Position);
            Assert.Equal(AiBehavior.GoToSettlement, MobileParty.MainParty.DefaultBehavior);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void ServerDrivenLeave_ClosesHideoutEncounterWithoutStagedResults()
    {
        var raid = CreateSharedHideout();
        var client = Clients.First();
        EnterHideoutBattleEncounter(client, raid.LeaderPartyId, raid.SettlementId, PlayerEncounterState.Wait);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
            LeaveSettlementAction.ApplyForParty(leader);
        }, MapEventDisabledMethods);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(MobileParty.MainParty.CurrentSettlement);
            Assert.Equal(settlement.GatePosition, MobileParty.MainParty.Position);
            Assert.Equal(AiBehavior.Hold, MobileParty.MainParty.DefaultBehavior);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void ServerDrivenLeaveDuringHideoutMission_KeepsEncounterForBossDuelAndLoot()
    {
        var raid = CreateSharedHideout();
        var client = Clients.First();
        string? banditClanId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            InfestHideout(settlement, "BossLineBandits");
            Assert.True(Server.ObjectManager.TryGetId(settlement.Hideout.MapFaction, out banditClanId));
        }, MapEventDisabledMethods);

        using (var fixture = new MissionEngineFixture())
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
                Assert.True(client.ObjectManager.TryGetObject<Clan>(banditClanId, out var banditClan));
                // Loaded from the bandit clan XML in a real campaign.
                banditClan.IsBanditFaction = true;
                Campaign.Current.MainParty = leader;
                // The party walked into the hideout, so the final hold shows the cleared hideout doesn't pull it back.
                leader._defaultBehavior = AiBehavior.GoToSettlement;
                Campaign.Current.PlayerEncounter = null;
                // The encounter the raid entry and the hideout mission open for the attacker.
                BattleMissionStartHandler.InitializePlayerEncounter(leader.MapEvent);
                fixture.CreateMission(client).Shell.MissionBehaviors.Add(ObjectHelper.SkipConstructor<HideoutMissionController>());
                Assert.True(BossOffersDuel());
            }, MapEventDisabledMethods);
            EnableHeadlessEncounterFinish(client);

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raid.LeaderPartyId, out var leader));
                LeaveSettlementAction.ApplyForParty(leader);
            }, MapEventDisabledMethods);

            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
                Assert.True(BossOffersDuel());
                Assert.Same(mapEvent, MobileParty.MainParty.MapEvent);
                Assert.Null(MobileParty.MainParty.CurrentSettlement);
                Assert.Equal(AiBehavior.GoToSettlement, MobileParty.MainParty.DefaultBehavior);
            }, MapEventDisabledMethods);
        }

        // The mission has ended, and the server clears the hideout for a party it already took out of it.
        var lootItemId = CreateHideoutLootItem();
        var prisonerId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(lootItemId, out var lootItem));
            mapEvent._battleState = BattleState.AttackerVictory;
            mapEvent._mapEventResultsApplied = true;
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new CommitMapEventResults(mapEvent));
            SendHideoutLoot(mapEvent, client, raid.LeaderPartyId, lootItem, 2, prisonerId);
            broker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
        });

        CollectHideoutResultsFromMap(client, hasWaitingMenu: false, hasLoot: true);
        client.Call(() => Assert.Equal(AiBehavior.Hold, MobileParty.MainParty.DefaultBehavior), MapEventDisabledMethods);
    }

    // Native's condition for the boss's "settle this one-on-one" line, without it only "I am not allowed to talk with you" is left.
    private static bool BossOffersDuel() => new HideoutConversationsCampaignBehavior().bandit_hideout_start_defender_on_condition();

    [Fact]
    public void HideoutClear_ClosesUninvolvedPlayersSettlementEncounter()
    {
        var raid = CreateSharedHideout(joinerJoinsBattle: false);
        var uninvolved = Clients.Last();
        SetMockPlayerEncounter(uninvolved);
        uninvolved.Call(() =>
        {
            Assert.True(uninvolved.ObjectManager.TryGetObject<MobileParty>(raid.JoinerPartyId, out var party));
            Assert.True(uninvolved.ObjectManager.TryGetObject<Settlement>(raid.SettlementId, out var settlement));
            Campaign.Current.MainParty = party;
            PlayerEncounter.Current.EncounterSettlementAux = settlement;
            Assert.Same(settlement, party.CurrentSettlement);
            Assert.Null(party.MapEvent);
        }, MapEventDisabledMethods);
        EnableHeadlessEncounterFinish(uninvolved);

        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
            mapEvent._battleState = BattleState.AttackerVictory;
            mapEvent._mapEventResultsApplied = true;
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new CommitMapEventResults(mapEvent));
            broker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
        });

        uninvolved.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(MobileParty.MainParty.CurrentSettlement);
        }, MapEventDisabledMethods);
    }

    private (string MapEventId, string SettlementId, string LeaderHeroId, string LeaderPartyId,
        string JoinerHeroId, string JoinerPartyId) CreateSharedHideout(bool joinerJoinsBattle = true,
        bool isSendTroops = false)
    {
        var (leaderHeroId, leaderPartyId) = CreatePlayerHeroParty("shared-hideout-leader");
        var (joinerHeroId, joinerPartyId) = CreatePlayerHeroParty("shared-hideout-joiner");
        var clients = Clients.ToArray();
        TestEnvironment.ConnectRegisteredPlayer(clients[0], "shared-hideout-leader");
        TestEnvironment.ConnectRegisteredPlayer(clients[1], "shared-hideout-joiner");
        string mapEventId = null, settlementId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerPartyId, out var joiner));
            leader.IsActive = true;
            joiner.IsActive = true;
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement._position = new CampaignVec2(Vec2.Zero, true);
            settlement.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Hideout>());
            // A new hideout starts hidden, as Hideout.OnInit leaves an authored one (the spotted state
            // is on the settlement, which is constructed visible).
            settlement.Hideout.OnInit();
            EnterSettlementAction.ApplyForParty(leader, settlement);
            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = MockMapEventVisual();
            mapEvent.Initialize(leader.Party, settlement.Party,
                new HideoutEventComponent(mapEvent, isSendTroops));
            mapEvent.MapEventVisual = null;
            EnterSettlementAction.ApplyForParty(joiner, settlement);
            if (joinerJoinsBattle)
                joiner.Party.MapEventSide = mapEvent.AttackerSide;
            if (!Campaign.Current.MapEventManager.MapEvents.Contains(mapEvent))
                Campaign.Current.MapEventManager.OnMapEventCreated(mapEvent);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));
        }, MapEventDisabledMethods);

        foreach (var client in Clients)
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                // A loaded campaign already has the native component link for its authored hideouts.
                settlement.SetSettlementComponent(settlement.Hideout);
            });

        return (mapEventId, settlementId, leaderHeroId, leaderPartyId, joinerHeroId, joinerPartyId);
    }

    private static readonly CampaignVec2 EnteredHideoutPosition = new(new Vec2(5f, 5f), true);

    // Runs one campaign map frame on a map state that is active only for that frame.
    private static void TickMapOnce()
    {
        var states = Game.Current.GameStateManager;
        var mapState = states.CreateState<MapState>();
        states._gameStates.Add(mapState);
        try
        {
            mapState.OnMapModeTick(0.1f);
        }
        finally
        {
            states._gameStates.Remove(mapState);
        }
    }

    // Puts the minimum number of bandit parties inside the hideout for it to count as infested.
    private static void InfestHideout(Settlement settlement, string partyIdPrefix)
    {
        var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
        banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
        for (var index = 0; index < Campaign.Current.Models.BanditDensityModel.NumberOfMinimumBanditPartiesInAHideoutToInfestIt; index++)
        {
            var bandits = BanditPartyComponent.CreateBanditParty($"{partyIdPrefix}{index}", banditClan,
                settlement.Hideout, false, null, settlement.Position);
            EnterSettlementAction.ApplyForParty(bandits, settlement);
        }
    }

    // Wins the hideout on the dedicated server and runs its result commit and finalize, which clear it.
    private void FinalizeVictoriousHideout(string mapEventId)
    {
        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            mapEvent._battleState = BattleState.AttackerVictory;
            mapEvent._mapEventResultsApplied = true;
            Server.Resolve<IMessageBroker>().Publish(this, new CommitMapEventResults(mapEvent));
            Server.Resolve<IMessageBroker>().Publish(this, new MapEventFinalizeAttempted(mapEvent));
            Assert.Null(Campaign.Current.MainParty);
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _));
        });
    }

    // Checks the hideout is empty and hidden, with the given parties outside it, on every instance.
    private void AssertHideoutClearedEverywhere(string settlementId, params string[] partyIds)
    {
        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.Empty(settlement.Parties);
                Assert.False(settlement.IsVisible);
                foreach (var partyId in partyIds)
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                    Assert.Null(party.CurrentSettlement);
                }
            });
    }

    // Matches the encounter BattleMissionStartHandler opens for a player who joined the hideout battle.
    private void EnterHideoutBattleEncounter(
        EnvironmentInstance client, string partyId, string settlementId, PlayerEncounterState state)
    {
        var encounter = SetMockPlayerEncounter(client);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Campaign.Current.MainParty = party;
            party.Position = EnteredHideoutPosition;
            party._defaultBehavior = AiBehavior.GoToSettlement;
            encounter._mapEvent = party.MapEvent;
            encounter.PlayerSide = BattleSideEnum.Attacker;
            encounter.EncounterSettlementAux = settlement;
            encounter.EncounterState = state;
            Assert.True(encounter._mapEvent.IsHideoutBattle);
            Assert.Same(settlement, party.CurrentSettlement);
        }, MapEventDisabledMethods);
        EnableHeadlessEncounterFinish(client);
    }

    private string CreateHideoutLootItem()
    {
        var lootItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(lootItemId, out var item));
                item.StringId = "hideout_result_loot";
                // Loot packets resolve authored items through the native catalog, as a loaded campaign does.
                MBObjectManager.Instance.RegisterObject(item);
            });
        return lootItemId;
    }

    private void SendHideoutLoot(MapEvent mapEvent, EnvironmentInstance client, string partyId, ItemObject? lootItem,
        int amount, string? prisonerId)
    {
        Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
        var mapEventParty = mapEvent.AttackerSide.Parties.Single(candidate => candidate.Party == party.Party);
        Assert.True(Server.ObjectManager.TryGetId(mapEvent, out var mapEventId));
        Assert.True(Server.ObjectManager.TryGetId(mapEventParty, out var mapEventPartyId));

        var items = new Dictionary<string, ItemRosterElement[]>();
        if (lootItem != null)
            items[mapEventPartyId] = new[] { new ItemRosterElement(lootItem, amount) };
        var prisoners = new Dictionary<string, TroopRosterData>();
        if (prisonerId != null)
            prisoners[mapEventPartyId] = new TroopRosterData(new[]
            {
                new TroopRosterElementData(Server.GetHandle<CharacterObject>(prisonerId), 1, 0, 0),
            });

        Server.Resolve<INetwork>().Send(client.NetPeer, new NetworkCommitMapEventResults(
            mapEventId,
            BattleSideEnum.Attacker,
            BattleSideEnum.Attacker,
            mapEventPartyId,
            new NetworkPlayerLootData(items, new Dictionary<string, TroopRosterData>(), prisoners)));
    }

    private static void SetHideoutPreparationTimeout(EnvironmentInstance instance, TimeSpan timeout)
    {
        instance.Call(() =>
        {
            var config = new Mock<INetworkConfig>();
            config.SetupGet(x => x.ObjectCreationTimeout).Returns(timeout);

            var coordinator = instance.Resolve<HideoutCampaignConsequencesHandler>();
            var configurationField = AccessTools.Field(
                typeof(HideoutCampaignConsequencesHandler),
                "configuration");
            Assert.NotNull(configurationField);
            configurationField.SetValue(coordinator, config.Object);
        });
    }
}
