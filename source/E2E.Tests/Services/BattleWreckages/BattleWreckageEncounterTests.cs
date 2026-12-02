using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.BattleWreckages;
using GameInterface.Services.BattleWreckages.Data;
using GameInterface.Services.BattleWreckages.Interfaces;
using GameInterface.Services.BattleWreckages.Messages;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.BattleWreckages;

public class BattleWreckageEncounterTests : BattleWreckageTestBase
{
    public BattleWreckageEncounterTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void ServerLeave_InvestigationCompleted_SyncsInvestigatedToAllClients()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        // Act
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));

            // Epic wreckages stay on the map once investigated, so clients still have one to check
            SetWreckageType(battleWreckage, BattleWreckage.WreckageType.Epic);

            var hero = GameObjectCreator.CreateInitializedObject<Hero>();
            var encounterTracker = Server.Resolve<IBattleWreckageEncounterTracker>();
            encounterTracker.AddEncounter(new BattleWreckageEncounter(hero, battleWreckage, CampaignTime.Zero));

            Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().LeaveWreckageEncounter(
                hero,
                BattleWreckageCampaignBehavior.WreckageLeaveReason.InvestigationCompleted);

            Assert.False(encounterTracker.TryGetEncounter(hero, out _));
        });

        // Assert
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
                Assert.True(battleWreckage.IsInvestigated);
            });
        }
    }

    [Fact]
    public void ServerSelect_RecoverTroops_DecidesThenRollsTroopsAndRestoresBehavior()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            var (hero, encounter, behavior, woundedTroop) = CreateRecoverTroopsEncounter(battleWreckageId);
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();

            var mainParty = Campaign.Current.MainParty;
            var behaviorLootedTroops = behavior._lootedTroops;
            var behaviorLootedItems = behavior._lootedItems;
            var behaviorConsequenceExplanations = behavior._consequenceExplanations;

            // Act, the first roll asks the player to decide on recovering troops
            campaignBehaviorInterface.SelectWreckageConsequences(hero);

            // Assert
            var decision = Assert.Single(Server.InternalMessages.GetMessages<RecoverTroopsDecisionRequired>());
            // A small wreckage rolls RandomInt(2, 5), whose max is exclusive
            Assert.InRange(decision.RecoverTroopCount, 2, 4);
            Assert.Equal(BattleWreckageCampaignBehavior.RecoverTroopsConsequenceId, encounter.OverriddenConsequenceId);
            Assert.Empty(Server.InternalMessages.GetMessages<WreckageInvestigationResultsApplied>());

            // The hero's medicine skill decides how many of the decided troops come back, and how long the rescue takes
            int expectedTroopCount;
            using (new MainHeroSubstitutionScope(hero, hero.PartyBelongedTo))
            {
                expectedTroopCount = behavior.GetEffectiveTroopCountToRecover(decision.RecoverTroopCount);
            }
            Assert.Equal(CampaignTime.Hours(Math.Max(2, expectedTroopCount)), decision.RequiredInvestigationDuration);
            Assert.Equal(decision.RequiredInvestigationDuration, encounter.RequiredInvestigationDuration);

            // Act, the accepted recovery rolls the troops
            campaignBehaviorInterface.AcceptRecoverTroops(hero);
            campaignBehaviorInterface.SelectWreckageConsequences(hero);

            // Assert, the results go out with the roll
            Assert.Single(Server.InternalMessages.GetMessages<RecoverTroopsDecisionRequired>());
            var results = Assert.Single(Server.InternalMessages.GetMessages<WreckageInvestigationResultsApplied>());
            Assert.Equal(expectedTroopCount, results.LootedTroops.TotalManCount);
            Assert.All(results.LootedTroops.GetTroopRoster(), element => Assert.Same(woundedTroop, element.Character));
            Assert.Single(results.ConsequenceExplanations);
            Assert.Equal(BattleWreckageEncounterPhase.ResultsSent, encounter.Phase);

            Assert.Same(mainParty, Campaign.Current.MainParty);
            Assert.Same(behaviorLootedTroops, behavior._lootedTroops);
            Assert.Same(behaviorLootedItems, behavior._lootedItems);
            Assert.Same(behaviorConsequenceExplanations, behavior._consequenceExplanations);
            Assert.Null(behavior._encounteredBattleWreckage);
            Assert.True(string.IsNullOrEmpty(behavior._currentOverriddenConsequenceId));
            Assert.False(behavior._isOverriddenConsequenceAccepted);
            Assert.Equal(0, behavior._recoverTroopCountsToAdd);
            Assert.Equal(CampaignTime.Zero, behavior._requiredInvestigationDuration);
            Assert.Equal(0, behavior._lootedGoldAmount);
            Assert.Empty(behavior._selectedConsequences);
        });
    }

    [Fact]
    public void ServerSelect_DeclinedRecoverTroops_RollsNothingFoundWithoutAskingAgain()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            var (hero, encounter, _, _) = CreateRecoverTroopsEncounter(battleWreckageId);
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();

            // Act, declining sends another select without accepting first, and a double-click sends it twice
            campaignBehaviorInterface.SelectWreckageConsequences(hero);
            campaignBehaviorInterface.SelectWreckageConsequences(hero);
            campaignBehaviorInterface.SelectWreckageConsequences(hero);

            // Assert, only the first decline rolls and sends results
            Assert.Single(Server.InternalMessages.GetMessages<RecoverTroopsDecisionRequired>());
            var results = Assert.Single(Server.InternalMessages.GetMessages<WreckageInvestigationResultsApplied>());
            Assert.Equal(0, results.LootedTroops.TotalManCount);
            Assert.Single(results.ConsequenceExplanations);
            Assert.Equal(BattleWreckageEncounterPhase.ResultsSent, encounter.Phase);
        });
    }

    [Fact]
    public void ServerSelect_LoadsDecisionThenResultsOnTheClient()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();
        var owner = Clients.First();
        string? woundedTroopId = null;
        Hero? hero = null;

        Server.Call(() =>
        {
            var (encounterHero, _, _, woundedTroop) = CreateRecoverTroopsEncounter(battleWreckageId);
            hero = encounterHero;
            Assert.True(Server.ObjectManager.TryGetId(woundedTroop, out woundedTroopId));
            Assert.True(Server.ObjectManager.TryGetId(hero, out var heroId));

            var playerManager = Server.Resolve<IPlayerManager>();
            var player = new Player("wreckage_looter", heroId, null, null, null);
            Assert.True(playerManager.AddPlayer(player));
            playerManager.TrySetPeer(player, owner.NetPeer);
        });

        BattleWreckageCampaignBehavior? clientBehavior = null;
        owner.Call(() => clientBehavior = AddBattleWreckageBehavior());
        using var menus = new MethodCallRecorder(Priority.First, AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));

        // Act, the first roll asks the player to decide on recovering troops
        Server.Call(() => Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().SelectWreckageConsequences(hero!));
        owner.PumpGameThread();

        // Assert, the client's wreckage menu reads the override to resume an interrupted rescue
        var decision = Assert.Single(Server.InternalMessages.GetMessages<RecoverTroopsDecisionRequired>());
        Assert.Equal(new[] { BattleWreckageCampaignBehavior.MenuIdRecoverTroopsDecision }, menus.MenusFor(owner));
        owner.Call(() =>
        {
            Assert.Equal(BattleWreckageCampaignBehavior.RecoverTroopsConsequenceId, clientBehavior!._currentOverriddenConsequenceId);
            Assert.Equal(decision.RecoverTroopCount, clientBehavior._recoverTroopCountsToAdd);
            Assert.Equal(decision.RequiredInvestigationDuration, clientBehavior._requiredInvestigationDuration);
        });
        menus.Clear();

        // Act, the accepted recovery rolls the troops
        Server.Call(() =>
        {
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
            campaignBehaviorInterface.AcceptRecoverTroops(hero!);
            campaignBehaviorInterface.SelectWreckageConsequences(hero!);
        });
        owner.PumpGameThread();

        // Assert, one message carries the results, so the client has them when it opens the connection menu
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkShowWreckageInvestigationResults>());
        var results = Assert.Single(Server.InternalMessages.GetMessages<WreckageInvestigationResultsApplied>());
        Assert.Equal(new[] { BattleWreckageCampaignBehavior.BattleWreckageResultsConnectionMenuId }, menus.MenusFor(owner));
        owner.Call(() =>
        {
            Assert.True(owner.ObjectManager.TryGetObject<CharacterObject>(woundedTroopId!, out var woundedTroop));
            Assert.Equal(results.LootedTroops.TotalManCount, clientBehavior!._lootedTroops.TotalManCount);
            Assert.All(clientBehavior._lootedTroops.GetTroopRoster(), element => Assert.Same(woundedTroop, element.Character));
            Assert.Single(clientBehavior._consequenceExplanations);
        });

        // Act, the player leaves the results menu
        Server.Call(() => Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().LeaveWreckageEncounter(
            hero!, BattleWreckageCampaignBehavior.WreckageLeaveReason.InvestigationCompleted));
        owner.PumpGameThread();

        // Assert, vanilla's next SetCurrentEncounteredBattleWreckage doesn't reset the recovery, so the close has to
        owner.Call(() =>
        {
            Assert.True(string.IsNullOrEmpty(clientBehavior!._currentOverriddenConsequenceId));
            Assert.Equal(0, clientBehavior._recoverTroopCountsToAdd);
            Assert.Empty(clientBehavior._lootedTroops.GetTroopRoster());
        });
    }

    [Fact]
    public void ServerSelect_GoldWithAHideoutMap_PaysAndPinsItForTheFinder()
    {
        // Arrange
        const int lootedGold = 500;
        const int lootedItemCount = 2;
        var battleWreckageId = CreateServerWreckage();
        var hideoutId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var owner = Clients.First();
        Hero? hero = null;
        var goldBefore = 0;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout));
            hideout.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Hideout>());
            hideout.IsVisible = false;
            Campaign.Current._hideouts.Add(hideout.Hideout);

            // What vanilla GainGoldConsequence does with its 50% hideout roll taken, so the roll doesn't depend on chance
            var behavior = AddBattleWreckageBehavior();
            behavior._wreckageConsequences.RemoveAll(consequence =>
                consequence.StringId != BattleWreckageCampaignBehavior.NothingFoundConsequenceId);
            behavior._wreckageConsequences.Add(new BattleWreckageCampaignBehavior.BattleWreckageConsequence(
                "GainGoldWithHideoutMap",
                condition: null,
                () =>
                {
                    behavior.AddLootedGold(lootedGold);
                    // A vanilla item, which exists on every machine like real loot
                    behavior._lootedItems.AddToCounts(DefaultItems.Grain, lootedItemCount);
                    behavior.AddConsequenceExplanation(new TextObject(lootedGold.ToString()));
                    hideout.IsVisible = true;
                    Campaign.Current.VisualTrackerManager.RegisterObject(hideout);
                },
                chance: 1f));

            hero = CreatePartyLeader();
            goldBefore = hero.Gold;
            Assert.True(Server.ObjectManager.TryGetId(hero, out var heroId));
            var playerManager = Server.Resolve<IPlayerManager>();
            var player = new Player("hideout_finder", heroId, null, null, null);
            Assert.True(playerManager.AddPlayer(player));
            playerManager.TrySetPeer(player, owner.NetPeer);

            var encounter = new BattleWreckageEncounter(hero, battleWreckage, CampaignTime.Zero);
            Server.Resolve<IBattleWreckageEncounterTracker>().AddEncounter(encounter);
        });

        owner.Call(() => AddBattleWreckageBehavior());
        using var menus = new MethodCallRecorder(Priority.First, AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));

        // Act
        Server.Call(() => Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().SelectWreckageConsequences(hero!));
        owner.PumpGameThread();

        // Assert, clients can't give gold, so the server pays the finder, and the server's pin isn't the finder's,
        // so the hideout goes with the results and the client pins it
        var results = Assert.Single(Server.InternalMessages.GetMessages<WreckageInvestigationResultsApplied>());
        Assert.Equal(lootedGold, results.LootedGoldAmount);
        Server.Call(() =>
        {
            Assert.Equal(goldBefore + lootedGold, hero!.Gold);
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout));
            Assert.Same(hideout, results.FoundHideout);
        });
        owner.Call(() =>
        {
            var clientBehavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();
            Assert.Equal(lootedGold, clientBehavior._lootedGoldAmount);
            Assert.Equal(lootedItemCount, clientBehavior._lootedItems.GetItemNumber(DefaultItems.Grain));
            Assert.True(owner.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout));
            Assert.True(Campaign.Current.VisualTrackerManager.CheckTracked(hideout));
        });
    }

    [Fact]
    public void ServerStart_NewWreckage_TracksEncounterWithVanillaDuration()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            var behavior = AddBattleWreckageBehavior();
            var hero = CreatePartyLeader();
            var mainParty = Campaign.Current.MainParty;

            // Act
            Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().StartWreckageEncounter(battleWreckage, hero);

            // Assert
            Assert.True(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out var encounter));
            Assert.Same(battleWreckage, encounter.BattleWreckage);
            Assert.Equal(BattleWreckageEncounterPhase.Investigating, encounter.Phase);

            // A small wreckage's base duration is 10 to 20 hours, and roguery takes off up to half of it
            Assert.InRange(encounter.RequiredInvestigationDuration.ToHours, 5, 20);

            var started = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterStarted>());
            Assert.False(started.IsInterrupted);
            Assert.Equal(encounter.RequiredInvestigationDuration, started.RequiredInvestigationDuration);

            // The substitution scope and the borrowed encountered wreckage are both put back
            Assert.Same(mainParty, Campaign.Current.MainParty);
            Assert.Null(behavior._encounteredBattleWreckage);
        });
    }

    [Fact]
    public void ServerStart_InterruptedWreckage_ResumesWithRemainingDuration()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        var clock = UseMapClock();
        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
                StartMapClock();
                AddBattleWreckageBehavior();
                var hero = CreatePartyLeader();
                var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();

                campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);
                InterruptWithThreeHoursLeft(hero, GetServerEncounter(hero).RequiredInvestigationDuration);

                Assert.True(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out var interruptedEncounter));
                var remainingDuration = interruptedEncounter.RequiredInvestigationDuration;

                // Act
                campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);

                // Assert
                Assert.True(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out var encounter));
                Assert.Same(interruptedEncounter, encounter);
                Assert.Equal(BattleWreckageEncounterPhase.Investigating, encounter.Phase);
                Assert.Equal(remainingDuration, encounter.RequiredInvestigationDuration);

                var started = Server.InternalMessages.GetMessages<WreckageEncounterStarted>().ToList();
                Assert.Equal(2, started.Count);
                Assert.True(started[1].IsInterrupted);
                Assert.Equal(remainingDuration, started[1].RequiredInvestigationDuration);
            });
        }
        finally
        {
            clock.UnpatchAll(clock.Id);
        }
    }

    // An uninvestigated Epic wreckage is locked like any other, only its investigated remains are open to everyone
    [Theory]
    [InlineData(BattleWreckage.WreckageType.Small)]
    [InlineData(BattleWreckage.WreckageType.Epic)]
    public void ServerStart_WreckageHeldByInterruptedPlayer_DeniesSecondPlayer(BattleWreckage.WreckageType wreckageType)
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            SetWreckageType(battleWreckage, wreckageType);

            AddBattleWreckageBehavior();
            var firstHero = CreatePartyLeader();
            var secondHero = CreatePartyLeader();
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
            var encounterTracker = Server.Resolve<IBattleWreckageEncounterTracker>();

            // The interrupted player keeps the wreckage so they can come back and resume
            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, firstHero);
            campaignBehaviorInterface.LeaveWreckageEncounter(firstHero, BattleWreckageCampaignBehavior.WreckageLeaveReason.PlayerInterrupted);

            // Act
            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, secondHero);

            // Assert
            var denied = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterDenied>());
            Assert.Same(secondHero, denied.MainHero);
            Assert.False(encounterTracker.TryGetEncounter(secondHero, out _));

            Assert.True(encounterTracker.TryGetEncounter(firstHero, out var firstEncounter));
            Assert.Same(battleWreckage, firstEncounter.BattleWreckage);
            Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterStarted>());
        });
    }

    [Fact]
    public void ServerPartyEncounter_AttackedInvestigator_InterruptsTheirInvestigation()
    {
        // Arrange, lord parties have a leader hero, which is what the encounter looks up
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            var behavior = AddBattleWreckageBehavior();
            var investigatorParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var attackerParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var hero = investigatorParty.LeaderHero;
            Assert.NotNull(hero);
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
            var encounterTracker = Server.Resolve<IBattleWreckageEncounterTracker>();

            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);

            // Act, vanilla's own handler, a party nobody tracks is attacked first, then the investigator
            behavior.OnPartyEncounter(investigatorParty.Party, attackerParty.Party);
            behavior.OnPartyEncounter(attackerParty.Party, investigatorParty.Party);

            // Assert
            Assert.True(encounterTracker.TryGetEncounter(hero, out var encounter));
            Assert.Equal(BattleWreckageEncounterPhase.Interrupted, encounter.Phase);
            var left = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
            Assert.Same(hero, left.MainHero);
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.PlayerInterrupted, left.Reason);
        });
    }

    [Fact]
    public void ServerPartyEncounter_AlreadyInterruptedInvestigator_KeepsTheirTimeAndExpiry()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        var clock = UseMapClock();
        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
                StartMapClock();
                var behavior = AddBattleWreckageBehavior();
                var hero = CreatePartyLeader();
                var attackerParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
                var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();

                campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);
                behavior.OnPartyEncounter(attackerParty.Party, hero.PartyBelongedTo.Party);
                Assert.True(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out var encounter));
                var remainingDuration = encounter.RequiredInvestigationDuration;
                var interruptedAt = encounter.LastInteractionTime;

                // Act, attacked again somewhere else after walking away
                AdvanceHours(5);
                behavior.OnPartyEncounter(attackerParty.Party, hero.PartyBelongedTo.Party);

                // Assert, another interrupt would cut the time left to an hour and hold the wreckage from others for another day
                Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
                Assert.Equal(remainingDuration, encounter.RequiredInvestigationDuration);
                Assert.Equal(interruptedAt, encounter.LastInteractionTime);
            });
        }
        finally
        {
            clock.UnpatchAll(clock.Id);
        }
    }

    [Fact]
    public void DisconnectedPlayer_OnTheLootScreens_FinishesTheirInvestigation()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            var hero = CreateDisconnectedPlayerLeader("loot_screen_leaver");
            SendNothingFoundResults(battleWreckage, hero);

            // Act
            Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().OnPlayerDisconnected();

            // Assert, kept as interrupted it would never expire, and coming back would roll and pay out again
            Assert.False(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out _));
            Assert.True(battleWreckage.IsInvestigated);
            Assert.DoesNotContain(battleWreckage, Campaign.Current.Wreckages);
            var left = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.InvestigationCompleted, left.Reason);
        });
    }

    [Fact]
    public void ServerStart_AfterAnAttackOnTheLootScreens_FinishesWithoutASecondRoll()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            var hero = CreatePartyLeader();
            var attackerParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
            var behavior = SendNothingFoundResults(battleWreckage, hero);

            // Act, the attack takes the player out of the results flow, then they click the wreckage again
            behavior.OnPartyEncounter(attackerParty.Party, hero.PartyBelongedTo.Party);
            // An interrupt here would close the encounter and clear the loot the client is still taking
            Assert.Empty(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);

            // Assert
            Assert.Empty(Server.InternalMessages.GetMessages<WreckageEncounterStarted>());
            var left = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.InvestigationCompleted, left.Reason);
            Assert.False(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out _));
            Assert.True(battleWreckage.IsInvestigated);
        });
    }

    [Fact]
    public void ServerPrisonerTaken_AfterTheirResults_FinishesTheInvestigation()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            var hero = CreatePartyLeader();
            var capturerParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var behavior = SendNothingFoundResults(battleWreckage, hero);

            // Act, vanilla's own handler, like losing a battle that started on the loot screens
            behavior.OnHeroPrisonerTakenEvent(capturerParty.Party, hero);

            // Assert, an expiry would leave the paid-out wreckage uninvestigated, so it could be rolled again
            var left = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.InvestigationCompleted, left.Reason);
            Assert.True(battleWreckage.IsInvestigated);
            Assert.False(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out _));
        });
    }

    [Fact]
    public void ServerStart_AnotherWreckageAfterResults_FinishesTheFirstAndStartsTheSecond()
    {
        // Arrange
        var firstWreckageId = CreateServerWreckage();
        var secondWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(firstWreckageId, out var firstWreckage));
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(secondWreckageId, out var secondWreckage));
            var hero = CreatePartyLeader();
            SendNothingFoundResults(firstWreckage, hero);

            // Act
            Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().StartWreckageEncounter(secondWreckage, hero);

            // Assert, replacing the encounter would drop the paid-out wreckage uninvestigated
            Assert.True(firstWreckage.IsInvestigated);
            var left = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterLeft>());
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.InvestigationCompleted, left.Reason);
            var started = Assert.Single(Server.InternalMessages.GetMessages<WreckageEncounterStarted>());
            Assert.Same(secondWreckage, started.BattleWreckage);
            Assert.False(started.IsInterrupted);
            Assert.True(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out var encounter));
            Assert.Same(secondWreckage, encounter.BattleWreckage);
        });
    }

    [Fact]
    public void ClientStart_InterruptedThenResumed_LoadsTheServersTimeLeft()
    {
        // Arrange, the first client's player investigates through the real request and reply messages
        var battleWreckageId = CreateServerWreckage();
        var owner = Clients.First();
        string? heroId = null;
        string? partyId = null;

        Server.Call(() =>
        {
            AddBattleWreckageBehavior();
            var hero = CreatePartyLeader();
            Assert.True(Server.ObjectManager.TryGetId(hero, out heroId));
            Assert.True(Server.ObjectManager.TryGetId(hero.PartyBelongedTo, out partyId));

            var playerManager = Server.Resolve<IPlayerManager>();
            var player = new Player("wreckage_investigator", heroId, partyId, null, null);
            Assert.True(playerManager.AddPlayer(player));
            playerManager.TrySetPeer(player, owner.NetPeer);
        });

        BattleWreckageCampaignBehavior? clientBehavior = null;
        owner.Call(() =>
        {
            clientBehavior = AddBattleWreckageBehavior();
            Assert.True(owner.ObjectManager.TryGetObject<MobileParty>(partyId!, out var party));
            Assert.True(owner.ObjectManager.TryGetObject<Hero>(heroId!, out var hero));
            Campaign.Current.MainParty = party;
            Game.Current.PlayerTroop = hero.CharacterObject;
        });
        using var menus = new MethodCallRecorder(Priority.First, AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu)));

        var clock = UseMapClock();
        try
        {
            Server.Call(StartMapClock);

            // Act
            RequestStartWreckageEncounter(owner, battleWreckageId, heroId!);

            // Assert, the client uses the server's duration, not its own roll
            CampaignTime rolledDuration = default;
            Server.Call(() => rolledDuration = GetServerEncounter(heroId!).RequiredInvestigationDuration);
            owner.Call(() =>
            {
                Assert.False(clientBehavior!._isEncounteredWreckageInterrupted);
                Assert.Equal(rolledDuration, clientBehavior._requiredInvestigationDuration);
            });

            // Act, the server interrupts the investigation
            CampaignTime remainingDuration = default;
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId!, out var hero));
                InterruptWithThreeHoursLeft(hero, rolledDuration);
                remainingDuration = GetServerEncounter(heroId!).RequiredInvestigationDuration;
            });
            owner.PumpGameThread();

            // Assert, the client keeps the wreckage to resume
            owner.Call(() =>
            {
                Assert.True(owner.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
                Assert.Same(battleWreckage, clientBehavior!._encounteredBattleWreckage);
            });

            // Act, coming back resumes
            RequestStartWreckageEncounter(owner, battleWreckageId, heroId!);

            // Assert
            owner.Call(() =>
            {
                Assert.True(clientBehavior!._isEncounteredWreckageInterrupted);
                Assert.Equal(remainingDuration, clientBehavior._requiredInvestigationDuration);
            });
            Assert.Equal(new[] { BattleWreckageCampaignBehavior.MenuIdBattleWreckage, BattleWreckageCampaignBehavior.MenuIdBattleWreckage }, menus.MenusFor(owner));
        }
        finally
        {
            clock.UnpatchAll(clock.Id);
        }
    }

    [Fact]
    public void DisconnectedPlayer_KeepsTheirInvestigationToResumeOnReturn()
    {
        // Arrange
        const int elapsedHours = 2;
        var battleWreckageId = CreateServerWreckage();
        var otherBattleWreckageId = CreateServerWreckage();

        var clock = UseMapClock();
        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
                Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(otherBattleWreckageId, out var otherBattleWreckage));
                StartMapClock();
                AddBattleWreckageBehavior();
                var hero = CreateDisconnectedPlayerLeader("wreckage_leaver");
                var connectedHero = CreatePartyLeader();
                var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
                var encounterTracker = Server.Resolve<IBattleWreckageEncounterTracker>();

                campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);
                campaignBehaviorInterface.StartWreckageEncounter(otherBattleWreckage, connectedHero);
                Assert.True(encounterTracker.TryGetEncounter(hero, out var encounter));
                Assert.True(encounterTracker.TryGetEncounter(connectedHero, out var connectedEncounter));
                var rolledDuration = encounter.RequiredInvestigationDuration;
                var connectedStartTime = connectedEncounter.InvestigationStartTime;
                AdvanceHours(elapsedHours);

                // Act
                campaignBehaviorInterface.OnPlayerDisconnected();

                // Assert, the encounter is kept as interrupted with the time it has left, and the hourly tick expires it from here
                Assert.Equal(BattleWreckageEncounterPhase.Interrupted, encounter.Phase);
                Assert.Equal(CampaignTime.Now, encounter.LastInteractionTime);
                var remainingDuration = encounter.RequiredInvestigationDuration;
                Assert.Equal(rolledDuration.ToHours - elapsedHours, remainingDuration.ToHours, 3);

                // A connected player's investigation keeps running
                Assert.Equal(BattleWreckageEncounterPhase.Investigating, connectedEncounter.Phase);
                Assert.Equal(connectedStartTime, connectedEncounter.InvestigationStartTime);
                Assert.Equal(CampaignTime.Zero, connectedEncounter.LastInteractionTime);

                // A second sweep has to skip it, otherwise the elapsed time counts from CampaignTime.Zero and
                // the 1 hour floor in the interrupt replaces the time left
                AdvanceHours(1);
                campaignBehaviorInterface.OnPlayerDisconnected();
                Assert.Equal(remainingDuration, encounter.RequiredInvestigationDuration);

                // Coming back resumes it
                campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, hero);
                var started = Server.InternalMessages.GetMessages<WreckageEncounterStarted>().ToList();
                Assert.Equal(3, started.Count);
                Assert.Same(hero, started[2].MainHero);
                Assert.True(started[2].IsInterrupted);
                Assert.Equal(remainingDuration, started[2].RequiredInvestigationDuration);
            });
        }
        finally
        {
            clock.UnpatchAll(clock.Id);
        }
    }

    [Fact]
    public void ServerStart_WreckageHeldByDisconnectedPlayer_GivesItToSecondPlayer()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            AddBattleWreckageBehavior();
            var offlineHero = CreateDisconnectedPlayerLeader("wreckage_holder");
            var secondHero = CreatePartyLeader();
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
            var encounterTracker = Server.Resolve<IBattleWreckageEncounterTracker>();

            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, offlineHero);
            campaignBehaviorInterface.OnPlayerDisconnected();
            Assert.True(encounterTracker.TryGetEncounter(offlineHero, out var offlineEncounter));
            Assert.Equal(BattleWreckageEncounterPhase.Interrupted, offlineEncounter.Phase);

            // Act
            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, secondHero);

            // Assert, the second player starts fresh and the offline player's investigation ends
            Assert.Empty(Server.InternalMessages.GetMessages<WreckageEncounterDenied>());
            Assert.False(encounterTracker.TryGetEncounter(offlineHero, out _));
            Assert.True(encounterTracker.TryGetEncounter(secondHero, out var encounter));
            Assert.Same(battleWreckage, encounter.BattleWreckage);
            var started = Server.InternalMessages.GetMessages<WreckageEncounterStarted>().ToList();
            Assert.Equal(2, started.Count);
            Assert.Same(secondHero, started[1].MainHero);
            Assert.False(started[1].IsInterrupted);
            var left = Server.InternalMessages.GetMessages<WreckageEncounterLeft>().ToList();
            Assert.Equal(2, left.Count);
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.PlayerInterrupted, left[0].Reason);
            Assert.Equal(BattleWreckageCampaignBehavior.WreckageLeaveReason.WreckageExpired, left[1].Reason);
            Assert.All(left, leave => Assert.Same(offlineHero, leave.MainHero));
        });
    }

    [Fact]
    public void ServerStart_InvestigatedEpicRemains_LetsSeveralPlayersView()
    {
        // Arrange
        var battleWreckageId = CreateServerWreckage();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            SetWreckageType(battleWreckage, BattleWreckage.WreckageType.Epic);
            battleWreckage.OnWreckageInvestigated();

            AddBattleWreckageBehavior();
            var firstHero = CreatePartyLeader();
            var secondHero = CreatePartyLeader();
            var campaignBehaviorInterface = Server.Resolve<IBattleWreckageCampaignBehaviorInterface>();
            var encounterTracker = Server.Resolve<IBattleWreckageEncounterTracker>();

            // Act
            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, firstHero);
            campaignBehaviorInterface.StartWreckageEncounter(battleWreckage, secondHero);

            // Assert
            Assert.Empty(Server.InternalMessages.GetMessages<WreckageEncounterDenied>());
            Assert.Equal(2, Server.InternalMessages.GetMessages<WreckageEncounterStarted>().Count());
            Assert.True(encounterTracker.TryGetEncounter(firstHero, out _));
            Assert.True(encounterTracker.TryGetEncounter(secondHero, out _));
        });
    }

    // Only the NothingFound fallback is left, so the roll always sends results, as the client reaches its loot screens.
    // Run inside Server.Call
    private BattleWreckageCampaignBehavior SendNothingFoundResults(BattleWreckage battleWreckage, Hero hero)
    {
        var behavior = AddBattleWreckageBehavior();
        behavior._wreckageConsequences.RemoveAll(consequence =>
            consequence.StringId != BattleWreckageCampaignBehavior.NothingFoundConsequenceId);

        var encounter = new BattleWreckageEncounter(hero, battleWreckage, CampaignTime.Zero);
        Server.Resolve<IBattleWreckageEncounterTracker>().AddEncounter(encounter);
        Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().SelectWreckageConsequences(hero);

        Assert.Single(Server.InternalMessages.GetMessages<WreckageInvestigationResultsApplied>());

        return behavior;
    }

    // Recover troops is the only consequence that can roll, and it always does, so no roll depends on chance.
    // Run inside Server.Call
    private (Hero Hero, BattleWreckageEncounter Encounter, BattleWreckageCampaignBehavior Behavior, CharacterObject WoundedTroop)
        CreateRecoverTroopsEncounter(string battleWreckageId)
    {
        Assert.True(Server.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));

        // Wounded low tier troops let vanilla RecoverTroopsCondition pass and are what gets recovered
        var woundedTroop = GameObjectCreator.CreateInitializedObject<CharacterObject>();
        battleWreckage.AttackerWoundedInBattle.AddToCounts(woundedTroop, 5, woundedCount: 5);

        var behavior = AddBattleWreckageBehavior();

        // NothingFound never rolls (chance -1) but stays as the fallback when nothing else is picked
        var recoverTroops = behavior.FindConsequenceWithId(BattleWreckageCampaignBehavior.RecoverTroopsConsequenceId);
        behavior._wreckageConsequences.RemoveAll(consequence =>
            consequence.StringId != BattleWreckageCampaignBehavior.NothingFoundConsequenceId);
        behavior._wreckageConsequences.Add(new BattleWreckageCampaignBehavior.BattleWreckageConsequence(
            recoverTroops.StringId, recoverTroops.Condition, recoverTroops.Consequence, chance: 1f, canOverride: true));

        var hero = CreatePartyLeader();

        // Running, as StartWreckageEncounter leaves it
        var encounter = new BattleWreckageEncounter(hero, battleWreckage, CampaignTime.Zero);
        Server.Resolve<IBattleWreckageEncounterTracker>().AddEncounter(encounter);

        return (hero, encounter, behavior, woundedTroop);
    }

    // A small wreckage never rolls 3 hours, so a resume can only show it if the time left was kept.
    // Needs UseMapClock and StartMapClock. Run inside Server.Call
    private void InterruptWithThreeHoursLeft(Hero hero, CampaignTime rolledDuration)
    {
        AdvanceHours((float)rolledDuration.ToHours - 3);
        Server.Resolve<IBattleWreckageCampaignBehaviorInterface>().LeaveWreckageEncounter(
            hero,
            BattleWreckageCampaignBehavior.WreckageLeaveReason.PlayerInterrupted);

        Assert.Equal(3, GetServerEncounter(hero).RequiredInvestigationDuration.ToHours, 3);
    }

    // Run inside Server.Call
    private BattleWreckageEncounter GetServerEncounter(string heroId)
    {
        Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
        return GetServerEncounter(hero);
    }

    // Run inside Server.Call
    private BattleWreckageEncounter GetServerEncounter(Hero hero)
    {
        Assert.True(Server.Resolve<IBattleWreckageEncounterTracker>().TryGetEncounter(hero, out var encounter));
        return encounter;
    }

    // Sends the client's start request the way vanilla OnPartyInteraction does, then lets the server reply
    private void RequestStartWreckageEncounter(EnvironmentInstance owner, string battleWreckageId, string heroId)
    {
        owner.Call(() =>
        {
            Assert.True(owner.ObjectManager.TryGetObject<BattleWreckage>(battleWreckageId, out var battleWreckage));
            Assert.True(owner.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            owner.Resolve<IMessageBroker>().Publish(this, new RequestStartWreckageEncounter(battleWreckage, hero));
        });
        Server.PumpGameThread();
        owner.PumpGameThread();
    }
}
