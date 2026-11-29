using Common.Messaging;
using Common.Network;
using Common.Util;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.BloodFeuds;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MobileParties.Handlers;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.BloodFeuds;

public class ExecutionCampaignBehaviorInterfaceTests : MapEventTestBase
{
    private static readonly System.Reflection.MethodBase[] ObituaryDisabled = { AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)) };

    private ExecutionCampaignBehavior behavior = null!;

    public ExecutionCampaignBehaviorInterfaceTests(ITestOutputHelper output) : base(output)
    {
        // The E2E campaign has no ExecutionCampaignBehavior, so its listeners only reach the patches once it's added
        Server.Call(() =>
        {
            behavior = new ExecutionCampaignBehavior();
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[] { behavior }));
            behavior.RegisterEvents();
        });
    }

    [Fact]
    public void PlayerExecutingAnotherPlayerClansMember_StartsTheFeudOnBothClans()
    {
        var (playerAId, _) = CreatePlayerHeroParty("PlayerA");
        var (playerBId, _) = CreatePlayerHeroParty("PlayerB");
        var clanAId = TestEnvironment.CreateRegisteredObject<Clan>();
        var clanBId = TestEnvironment.CreateRegisteredObject<Clan>();
        var victimId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var playerA = Server.GetRegisteredObject<Hero>(playerAId);
            var playerB = Server.GetRegisteredObject<Hero>(playerBId);
            var clanA = Server.GetRegisteredObject<Clan>(clanAId);
            var clanB = Server.GetRegisteredObject<Clan>(clanBId);
            var victim = Server.GetRegisteredObject<Hero>(victimId);

            using (new AllowedThread())
            {
                clanA.InitMembers();
                clanB.InitMembers();
                playerA.Clan = clanA;
                clanA.SetLeader(playerA);
                playerB.Clan = clanB;
                clanB.SetLeader(playerB);
                victim.Clan = clanB;
            }

            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;

            behavior.OnHeroKilled(victim, playerA, KillCharacterAction.KillCharacterActionDetail.Executed);

            var executingSide = feuds[clanAId][clanBId];
            var executedSide = feuds[clanBId][clanAId];
            Assert.Equal((true, 0, 1), (executingSide.HasBloodFeud, executingSide.ExecutionsDoneCount, executingSide.ExecutionsReceivedCount));
            Assert.Equal((true, 1, 0), (executedSide.HasBloodFeud, executedSide.ExecutionsDoneCount, executedSide.ExecutionsReceivedCount));
        });
    }

    [Fact]
    public void LordExecutingAPlayerClanMember_StartsAFeudWithThatClan()
    {
        var (playerId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var lordClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var lordId = TestEnvironment.CreateRegisteredObject<Hero>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var player = Server.GetRegisteredObject<Hero>(playerId);
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var lordClan = Server.GetRegisteredObject<Clan>(lordClanId);
            var lord = Server.GetRegisteredObject<Hero>(lordId);
            var member = Server.GetRegisteredObject<Hero>(memberId);

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                lordClan.InitMembers();
                player.Clan = playerClan;
                playerClan.SetLeader(player);
                member.Clan = playerClan;
                lord.Clan = lordClan;
                lordClan.SetLeader(lord);
            }

            Server.Resolve<IPlayerManager>().SetPeer("ClanLeader", Clients.First().NetPeer);
            Server.NetworkSentMessages.Clear();

            behavior.OnHeroKilled(member, lord, KillCharacterAction.KillCharacterActionDetail.Executed);

            var feud = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds[playerClanId][lordClanId];
            Assert.Equal((true, 1, 0), (feud.HasBloodFeud, feud.ExecutionsDoneCount, feud.ExecutionsReceivedCount));
            var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
            Assert.Equal((true, ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail.StartedByAIExecutePlayerRelative), (notice.HasBloodFeud, notice.Detail));
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudClanMemberExecuted>());
            Assert.Equal(Campaign.Current.Models.DiplomacyModel.MinRelationLimit, CharacterRelationManager.GetHeroRelation(player, lord));
        });
    }

    [Fact]
    public void PlayerChangingClan_IsSentTheNewClansFeuds()
    {
        var (playerId, _) = CreatePlayerHeroParty("Joiner");
        var oldClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var newClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();
        long executionDateTicks = 0;

        Server.Call(() =>
        {
            var player = Server.GetRegisteredObject<Hero>(playerId);
            var oldClan = Server.GetRegisteredObject<Clan>(oldClanId);
            var newClan = Server.GetRegisteredObject<Clan>(newClanId);
            executionDateTicks = CampaignTime.DaysFromNow(3).NumTicks;

            using (new AllowedThread())
            {
                oldClan.InitMembers();
                newClan.InitMembers();
                player.Clan = oldClan;
            }

            Server.Resolve<IPlayerManager>().SetPeer("Joiner", Clients.First().NetPeer);
            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[newClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true } };
            data.PlayerClanPendingSettlementExecutions[newClanId] = new() { [memberId] = new PendingSettlementExecution(feudClanId, executionDateTicks) };

            player.Clan = newClan;

            var update = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkUpdateBloodFeuds>());
            Assert.True(update.Feuds[feudClanId].HasBloodFeud);
            // A player entering the clan has none of its countdown notices yet
            var pending = Assert.Single(update.PendingExecutions);
            Assert.Equal((memberId, feudClanId, executionDateTicks), (pending.Key, pending.Value.CapturerClanId, pending.Value.ExecutionDateTicks));
            // The server keeps feuds per player clan, so only clients set vanilla's flag
            Assert.False(Server.GetRegisteredObject<Clan>(feudClanId).HasBloodFeudWithPlayer);
        });

        var client = Clients.First();
        client.PumpGameThread();
        client.Call(() => Assert.True(client.GetRegisteredObject<Clan>(feudClanId).HasBloodFeudWithPlayer));
    }

    [Fact]
    public void JoiningClient_AppliesItsClansFeudsFromTheTransferredSession()
    {
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var otherClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var client = Clients.First();
        var feuds = new Dictionary<string, Dictionary<string, BloodFeudData>>
        {
            [playerClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true, ExecutionsDoneCount = 1, ExecutionsReceivedCount = 2 } },
        };

        client.Call(() =>
        {
            var hero = client.GetRegisteredObject<Hero>(heroId);
            var playerClan = client.GetRegisteredObject<Clan>(playerClanId);
            using (new AllowedThread())
            {
                playerClan.InitMembers();
                hero.Clan = playerClan;
            }

            var messageBroker = client.Resolve<IMessageBroker>();
            messageBroker.Publish(this, new InitializeClientBloodFeudData(new BloodFeudPlayerData(feuds, null, null)));
            messageBroker.Publish(this, new PlayerHeroChanged(null, hero));
        }, new[]
        {
            AccessTools.Method(typeof(InteractionsInitializationHandler), "Handle", new[] { typeof(MessagePayload<PlayerHeroChanged>) }),
        });
        client.PumpGameThread();

        client.Call(() =>
        {
            var feudClan = client.GetRegisteredObject<Clan>(feudClanId);
            Assert.Equal((true, 1, 2), (feudClan.HasBloodFeudWithPlayer, feudClan.BloodFeudExecutionsDoneCount, feudClan.BloodFeudExecutionsReceivedCount));
            Assert.False(client.GetRegisteredObject<Clan>(otherClanId).HasBloodFeudWithPlayer);
        });
    }

    [Fact]
    public void LeaderPayingRansom_EndsTheFeudForTheServersBloodMoney()
    {
        var (playerId, playerClanId, feudClanId, feud) = SetUpRansom("Payer", gold: 100000);

        Clients.First().Call(() => Clients.First().Resolve<INetwork>().SendAll(new NetworkSettleBloodFeudByRansomPayment(feudClanId, 55000)));
        Server.PumpGameThread();

        Server.Call(() => Assert.Equal(100000 - 55000, Server.GetRegisteredObject<Hero>(playerId).Gold));
        Assert.Equal((false, 0, 0), (feud.HasBloodFeud, feud.ExecutionsDoneCount, feud.ExecutionsReceivedCount));
        var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
        Assert.Equal((ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail.SettledByRansomPayment, false), (notice.Detail, notice.SettledByAgreement));
    }

    [Theory]
    // A stale quote, from counts an execution has since changed
    [InlineData(5000, 100000)]
    // The right quote without the gold to pay it
    [InlineData(55000, 1000)]
    public void LeaderPayingRansom_ThatTheServerRefuses_KeepsTheFeudAndTellsThePlayer(int quotedBloodMoney, int gold)
    {
        var (playerId, _, feudClanId, feud) = SetUpRansom("Payer", gold);

        Clients.First().Call(() => Clients.First().Resolve<INetwork>().SendAll(new NetworkSettleBloodFeudByRansomPayment(feudClanId, quotedBloodMoney)));
        Server.PumpGameThread();

        Server.Call(() => Assert.Equal(gold, Server.GetRegisteredObject<Hero>(playerId).Gold));
        Assert.Equal((true, 1, 2), (feud.HasBloodFeud, feud.ExecutionsDoneCount, feud.ExecutionsReceivedCount));
        Assert.Single(Server.NetworkSentMessages.GetMessages<SendInformationMessage>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
    }

    [Fact]
    public void RelationRisingToTheEndLevel_EndsThePlayerClansFeud()
    {
        var (playerId, _) = CreatePlayerHeroParty("Forgiver");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var player = Server.GetRegisteredObject<Hero>(playerId);
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var feudClan = Server.GetRegisteredObject<Clan>(feudClanId);
            var feudLeader = Server.GetRegisteredObject<Hero>(feudLeaderId);

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                feudClan.InitMembers();
                player.Clan = playerClan;
                playerClan.SetLeader(player);
                feudLeader.Clan = feudClan;
                feudClan.SetLeader(feudLeader);
            }

            Server.Resolve<IPlayerManager>().SetPeer("Forgiver", Clients.First().NetPeer);
            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;
            feuds[playerClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true } };
            Server.NetworkSentMessages.Clear();

            CharacterRelationManager.SetHeroRelation(player, feudLeader, ExecutionCampaignBehavior.BloodFeudEndRelationLevel);
            behavior.OnHeroRelationChanged(player, feudLeader, 0, false, ChangeRelationAction.ChangeRelationDetail.Default, player, feudLeader);

            Assert.False(feuds[playerClanId][feudClanId].HasBloodFeud);
            var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
            Assert.Equal(ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail.SettledByRelationIncrease, notice.Detail);
        });
    }

    [Fact]
    public void ClanMemberInAFeudedClansPrison_GetsAPendingExecution_ThatEndsWhenTheTownChangesHands()
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var captorClan = GameObjectCreator.CreateInitializedObject<Clan>();
            var newOwnerClan = GameObjectCreator.CreateInitializedObject<Clan>();
            Assert.True(Server.ObjectManager.TryGetId(captorClan, out var captorClanId));

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                member.Clan = playerClan;
            }
            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[playerClanId] = new() { [captorClanId] = new BloodFeudData { HasBloodFeud = true } };
            Server.Resolve<IPlayerManager>().SetPeer("ClanLeader", Clients.First().NetPeer);
            Server.NetworkSentMessages.Clear();

            var settlement = ImprisonInTown(member, captorClan);
            behavior.OnPrisonersChangedInSettlement(settlement, null, member, false);

            var pending = data.PlayerClanPendingSettlementExecutions[playerClanId][memberId];
            long executionDateTicks = CampaignTime.DaysFromNow(ExecutionCampaignBehavior.DaysTillBloodFeudExecutionInSettlement).NumTicks;
            Assert.Equal((captorClanId, executionDateTicks), (pending.CapturerClanId, pending.ExecutionDateTicks));
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionStarted>());
            Assert.False(CanBeReleased(member));

            using (new AllowedThread())
            {
                settlement.Town.OwnerClan = newOwnerClan;
            }
            behavior.OnSettlementOwnerChanged(settlement, false, null, null, null, ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail.Default);

            Assert.Empty(data.PlayerClanPendingSettlementExecutions[playerClanId]);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionCancelled>());
            Assert.True(CanBeReleased(member));
        });
    }

    [Fact]
    public void PendingSettlementExecution_WhoseCapturerClanWasDestroyed_IsCancelled()
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var captorClan = GameObjectCreator.CreateInitializedObject<Clan>();
            Assert.True(Server.ObjectManager.TryGetId(captorClan, out var captorClanId));

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                member.Clan = playerClan;
            }
            ImprisonInTown(member, captorClan);
            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[playerClanId] = new() { [captorClanId] = new BloodFeudData { HasBloodFeud = true } };
            data.PlayerClanPendingSettlementExecutions[playerClanId] = new()
            {
                [memberId] = new PendingSettlementExecution(captorClanId, CampaignTime.DaysFromNow(3).NumTicks),
            };
            Server.Resolve<IPlayerManager>().SetPeer("ClanLeader", Clients.First().NetPeer);
            Server.NetworkSentMessages.Clear();

            // DestroyClanAction's prefix unregisters the clan before its OnClanDestroyed listeners run
            Assert.True(Server.ObjectManager.Remove(captorClan));
            behavior.OnClanDestroyed(captorClan);

            Assert.Empty(data.PlayerClanPendingSettlementExecutions[playerClanId]);
            var cancelled = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionCancelled>());
            Assert.Equal((memberId, captorClanId), (cancelled.ClanMemberId, cancelled.FeudedClanId));
            Assert.True(CanBeReleased(member));
        });
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(3, true)]
    public void PendingSettlementExecution_ExecutesTheClanMemberOnTheDailyTickOnceItsDateHasPassed(int executionInDays, bool survives)
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();
        var captorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var captorLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var captorClan = Server.GetRegisteredObject<Clan>(captorClanId);

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                captorClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                member.Clan = playerClan;
                Server.GetRegisteredObject<Hero>(captorLeaderId).Clan = captorClan;
                captorClan.SetLeader(Server.GetRegisteredObject<Hero>(captorLeaderId));
            }
            ImprisonInTown(member, captorClan);

            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[playerClanId] = new() { [captorClanId] = new BloodFeudData { HasBloodFeud = true } };
            data.PlayerClanPendingSettlementExecutions[playerClanId] = new()
            {
                [memberId] = new PendingSettlementExecution(captorClanId, CampaignTime.DaysFromNow(executionInDays).NumTicks),
            };

            behavior.DailyTickHero(member);

            Assert.Equal(survives, member.IsAlive);
        }, ObituaryDisabled);
        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    // Executions between two player clans are never automatic
    [InlineData(true, true, true)]
    public void DailyRoll_ExecutesAHeldClanMemberOnlyForAFeudingAICaptor(bool hasBloodFeud, bool captorIsPlayerClan, bool survives)
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var (captorClanLeaderId, _) = CreatePlayerHeroParty("CaptorClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var captorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            using var random = new RandomFloatScope(0.5f);
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var captorClan = Server.GetRegisteredObject<Clan>(captorClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var captorParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                captorClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                playerClan.SetLeader(Server.GetRegisteredObject<Hero>(leaderId));
                if (captorIsPlayerClan) Server.GetRegisteredObject<Hero>(captorClanLeaderId).Clan = captorClan;
                member.Clan = playerClan;
                captorParty.ActualClan = captorClan;
                captorParty.LeaderHero.Clan = captorClan;
                captorClan.SetLeader(captorParty.LeaderHero);
            }
            TakePrisonerAction.Apply(captorParty.Party, member);
            // Ten days in a feuding captor's hands make vanilla's chance certain
            member.CaptivityStartTime = CampaignTime.DaysFromNow(-10);

            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;
            feuds[playerClanId] = new() { [captorClanId] = new BloodFeudData { HasBloodFeud = hasBloodFeud } };

            behavior.DailyTickHero(member);

            Assert.Equal(survives, member.IsAlive);
        }, ObituaryDisabled);
        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(false, false)]
    // Executions between two player clans are never automatic
    [InlineData(true, true)]
    public void CapturedPlayer_IsExecutedByAFeudingAICaptorOnTheNextTick(bool captorIsPlayerClan, bool survives)
    {
        var (playerId, playerPartyId) = CreatePlayerHeroParty("Captive");
        var (captorClanLeaderId, _) = CreatePlayerHeroParty("CaptorClanLeader");
        var captorPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var captorClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope(players: true);
            var player = Server.GetRegisteredObject<Hero>(playerId);
            var playerParty = Server.GetRegisteredObject<MobileParty>(playerPartyId);
            var captorParty = Server.GetRegisteredObject<MobileParty>(captorPartyId);
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var captorClan = Server.GetRegisteredObject<Clan>(captorClanId);

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                captorClan.InitMembers();
                player.Clan = playerClan;
                playerClan.SetLeader(player);
                if (captorIsPlayerClan) Server.GetRegisteredObject<Hero>(captorClanLeaderId).Clan = captorClan;
                captorParty.ActualClan = captorClan;
                captorParty.LeaderHero.Clan = captorClan;
                playerParty.MemberRoster.AddToCounts(player.CharacterObject, 1);
                player.PartyBelongedTo = playerParty;
            }
            // Relations stay at 0, so only the feud makes the execution certain
            Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds[playerClanId] = new()
            {
                [captorClanId] = new BloodFeudData { HasBloodFeud = true },
            };

            TakePrisonerAction.Apply(captorParty.Party, player);
            Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick());

            Assert.Equal(survives, player.IsAlive);
        }, MapEventDisabledMethods.Concat(ObituaryDisabled).Append(
            // The executed player's captivity ends, and the E2E campaign has no map scene to teleport their party on
            AccessTools.Method(typeof(MobileParty), nameof(MobileParty.TeleportPartyToOutSideOfEncounterRadius))));
        Server.PumpGameThread();
    }

    [Fact]
    public void ClanPartyCapturingAFeudedClansLord_ExecutesThemAfterTheBattle()
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();
        var lordId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var feudClan = Server.GetRegisteredObject<Clan>(feudClanId);
            var lord = Server.GetRegisteredObject<Hero>(lordId);
            var clanParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                feudClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                clanParty.ActualClan = playerClan;
                clanParty.LeaderHero.Clan = playerClan;
                lord.Clan = feudClan;
                Server.GetRegisteredObject<Hero>(feudLeaderId).Clan = feudClan;
                feudClan.SetLeader(Server.GetRegisteredObject<Hero>(feudLeaderId));
            }
            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[playerClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true } };

            TakePrisonerAction.Apply(clanParty.Party, lord);

            Assert.Equal(new[] { lordId }, data.PlayerClanHeroesPendingMapEventEndExecution[playerClanId]);
            Assert.False(CanBeReleased(lord));

            using (new RandomFloatScope(0f))
            {
                behavior.QuarterHourlyTick();
            }

            Assert.False(lord.IsAlive);
        }, ObituaryDisabled);
        Server.PumpGameThread();
    }

    [Fact]
    public void ClanPartyHoldingALordForExecution_ReleasesThemOnceTheFeudIsSettled()
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();
        var lordId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var leader = Server.GetRegisteredObject<Hero>(leaderId);
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var feudClan = Server.GetRegisteredObject<Clan>(feudClanId);
            var feudLeader = Server.GetRegisteredObject<Hero>(feudLeaderId);
            var lord = Server.GetRegisteredObject<Hero>(lordId);
            var clanParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                feudClan.InitMembers();
                leader.Clan = playerClan;
                playerClan.SetLeader(leader);
                clanParty.ActualClan = playerClan;
                clanParty.LeaderHero.Clan = playerClan;
                lord.Clan = feudClan;
                feudLeader.Clan = feudClan;
                feudClan.SetLeader(feudLeader);
            }
            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[playerClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true } };
            TakePrisonerAction.Apply(clanParty.Party, lord);

            CharacterRelationManager.SetHeroRelation(leader, feudLeader, ExecutionCampaignBehavior.BloodFeudEndRelationLevel);
            behavior.OnHeroRelationChanged(leader, feudLeader, 0, false, ChangeRelationAction.ChangeRelationDetail.Default, leader, feudLeader);

            Assert.Empty(data.PlayerClanHeroesPendingMapEventEndExecution[playerClanId]);
            Assert.True(CanBeReleased(lord));
        });
    }

    [Fact]
    public void ClanPartyLeaderMovingToAnotherFeudingPlayerClan_TakesTheirPrisonersPendingExecutionsAlong()
    {
        var (oldLeaderId, _) = CreatePlayerHeroParty("OldClanLeader");
        var (newLeaderId, _) = CreatePlayerHeroParty("NewClanLeader");
        var oldClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var newClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var lordId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var oldClan = Server.GetRegisteredObject<Clan>(oldClanId);
            var newClan = Server.GetRegisteredObject<Clan>(newClanId);
            var feudClan = Server.GetRegisteredObject<Clan>(feudClanId);
            var lord = Server.GetRegisteredObject<Hero>(lordId);
            var clanParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                oldClan.InitMembers();
                newClan.InitMembers();
                feudClan.InitMembers();
                Server.GetRegisteredObject<Hero>(oldLeaderId).Clan = oldClan;
                Server.GetRegisteredObject<Hero>(newLeaderId).Clan = newClan;
                clanParty.ActualClan = oldClan;
                clanParty.LeaderHero.Clan = oldClan;
                lord.Clan = feudClan;
            }
            TakePrisonerAction.Apply(clanParty.Party, lord);

            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[oldClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true } };
            data.PlayerClanBloodFeuds[newClanId] = new() { [feudClanId] = new BloodFeudData { HasBloodFeud = true } };
            data.PlayerClanHeroesPendingMapEventEndExecution[oldClanId] = new() { lordId };

            clanParty.LeaderHero.Clan = newClan;

            Assert.Empty(data.PlayerClanHeroesPendingMapEventEndExecution[oldClanId]);
            Assert.Equal(new[] { lordId }, data.PlayerClanHeroesPendingMapEventEndExecution[newClanId]);
        });
    }

    [Fact]
    public void ClanMemberHeldByAFeudedClansParty_CantBeReleasedUntilTheFeudEnds()
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var feudClan = Server.GetRegisteredObject<Clan>(feudClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var feudParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                feudClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                member.Clan = playerClan;
                feudParty.ActualClan = feudClan;
                feudParty.LeaderHero.Clan = feudClan;
            }
            TakePrisonerAction.Apply(feudParty.Party, member);

            var feud = new BloodFeudData { HasBloodFeud = true };
            Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds[playerClanId] = new() { [feudClanId] = feud };

            Assert.False(CanBeReleased(member));

            feud.HasBloodFeud = false;
            Assert.True(CanBeReleased(member));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FeudingClansPartyDonatingAPlayerClanMember_GivesThatClanAPendingExecution_UnlessItsAPlayerClan(bool donorIsPlayerClan)
    {
        var (leaderId, _) = CreatePlayerHeroParty("ClanLeader");
        var (donorClanLeaderId, _) = CreatePlayerHeroParty("DonorClanLeader");
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var donorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var donorClan = Server.GetRegisteredObject<Clan>(donorClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var townOwnerClan = GameObjectCreator.CreateInitializedObject<Clan>();
            var donorParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                donorClan.InitMembers();
                Server.GetRegisteredObject<Hero>(leaderId).Clan = playerClan;
                if (donorIsPlayerClan) Server.GetRegisteredObject<Hero>(donorClanLeaderId).Clan = donorClan;
                member.Clan = playerClan;
                donorParty.ActualClan = donorClan;
            }
            var settlement = ImprisonInTown(member, townOwnerClan);
            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[playerClanId] = new() { [donorClanId] = new BloodFeudData { HasBloodFeud = true } };
            var donated = new FlattenedTroopRoster();
            donated.Add(member.CharacterObject, 1);

            behavior.OnPrisonerDonatedToSettlement(donorParty, donated, settlement);

            if (donorIsPlayerClan)
            {
                Assert.False(data.PlayerClanPendingSettlementExecutions.TryGetValue(playerClanId, out var pendingExecutions) && pendingExecutions.Count > 0);
            }
            else
            {
                Assert.Equal(donorClanId, data.PlayerClanPendingSettlementExecutions[playerClanId][memberId].CapturerClanId);
            }
        });
    }

    [Fact]
    public void ClanMemberMovingToAPlayerClanWithoutTheFeud_EndsTheirPendingSettlementExecution()
    {
        var (oldLeaderId, _) = CreatePlayerHeroParty("OldClanLeader");
        var (newLeaderId, _) = CreatePlayerHeroParty("NewClanLeader");
        var oldClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var newClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var oldClan = Server.GetRegisteredObject<Clan>(oldClanId);
            var newClan = Server.GetRegisteredObject<Clan>(newClanId);
            var member = Server.GetRegisteredObject<Hero>(memberId);
            var captorClan = GameObjectCreator.CreateInitializedObject<Clan>();
            Assert.True(Server.ObjectManager.TryGetId(captorClan, out var captorClanId));

            using (new AllowedThread())
            {
                oldClan.InitMembers();
                newClan.InitMembers();
                Server.GetRegisteredObject<Hero>(oldLeaderId).Clan = oldClan;
                Server.GetRegisteredObject<Hero>(newLeaderId).Clan = newClan;
                member.Clan = oldClan;
            }
            ImprisonInTown(member, captorClan);

            var data = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;
            data.PlayerClanBloodFeuds[oldClanId] = new() { [captorClanId] = new BloodFeudData { HasBloodFeud = true } };
            data.PlayerClanPendingSettlementExecutions[oldClanId] = new()
            {
                [memberId] = new PendingSettlementExecution(captorClanId, CampaignTime.DaysFromNow(3).NumTicks),
            };
            Server.Resolve<IPlayerManager>().SetPeer("OldClanLeader", Clients.First().NetPeer);
            Server.NetworkSentMessages.Clear();

            member.Clan = newClan;

            Assert.Empty(data.PlayerClanPendingSettlementExecutions[oldClanId]);
            Assert.False(data.PlayerClanPendingSettlementExecutions.ContainsKey(newClanId));
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionCancelled>());
            Assert.True(CanBeReleased(member));
        });
    }

    private (string playerId, string playerClanId, string feudClanId, BloodFeudData feud) SetUpRansom(string controllerId, int gold)
    {
        var (playerId, _) = CreatePlayerHeroParty(controllerId);
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var feudLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();
        // The server prices this at 5000 + 50000 for the one execution it's behind
        var feud = new BloodFeudData { HasBloodFeud = true, ExecutionsDoneCount = 1, ExecutionsReceivedCount = 2 };

        Server.Call(() =>
        {
            var player = Server.GetRegisteredObject<Hero>(playerId);
            var playerClan = Server.GetRegisteredObject<Clan>(playerClanId);
            var feudClan = Server.GetRegisteredObject<Clan>(feudClanId);
            var feudLeader = Server.GetRegisteredObject<Hero>(feudLeaderId);

            using (new AllowedThread())
            {
                playerClan.InitMembers();
                feudClan.InitMembers();
                player.Clan = playerClan;
                playerClan.SetLeader(player);
                feudLeader.Clan = feudClan;
                feudClan.SetLeader(feudLeader);
                player.Gold = gold;
            }

            Server.Resolve<IPlayerManager>().SetPeer(controllerId, Clients.First().NetPeer);
            Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds[playerClanId] = new() { [feudClanId] = feud };
        });
        Server.NetworkSentMessages.Clear();

        return (playerId, playerClanId, feudClanId, feud);
    }

    private bool CanBeReleased(Hero hero)
    {
        bool canBeReleased = true;
        behavior.CanHeroBeReleased(hero, ref canBeReleased);
        return canBeReleased;
    }

    private static Settlement ImprisonInTown(Hero prisoner, Clan townOwner)
    {
        var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
        var town = GameObjectCreator.CreateInitializedObject<Town>();
        using (new AllowedThread())
        {
            settlement.Town = town;
            settlement.SetSettlementComponent(town);
            town.OwnerClan = townOwner;
        }
        TakePrisonerAction.Apply(settlement.Party, prisoner);
        return settlement;
    }

    private sealed class ExecutionOptionsScope : IDisposable
    {
        private readonly ModOptions previousOptions = ModConfigProvider.ModOptions;

        public ExecutionOptionsScope(bool players = false)
        {
            ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData
            {
                EnableHeroExecutions = true,
                EnablePlayerClanMemberExecutions = true,
                EnablePlayerExecutions = players,
            });
        }

        public void Dispose() => ModConfigProvider.ModOptions = previousOptions;
    }

    private sealed class RandomFloatScope : IDisposable
    {
        private static float randomFloat;
        private readonly Harmony harmony = new($"{nameof(ExecutionCampaignBehaviorInterfaceTests)}.{Guid.NewGuid():N}");

        public RandomFloatScope(float value)
        {
            randomFloat = value;
            harmony.Patch(AccessTools.PropertyGetter(typeof(MBRandom), nameof(MBRandom.RandomFloat)),
                prefix: new HarmonyMethod(typeof(RandomFloatScope), nameof(RandomFloatPrefix)));
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        private static bool RandomFloatPrefix(ref float __result)
        {
            __result = randomFloat;
            return false;
        }
    }
}
