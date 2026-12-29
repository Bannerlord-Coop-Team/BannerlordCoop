using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using E2E.Tests.Environment.Extensions;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.BloodFeuds;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Interfaces;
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

    private readonly ExecutionCampaignBehavior behavior;

    private BloodFeudPlayerData ServerFeudData => Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData;

    public ExecutionCampaignBehaviorInterfaceTests(ITestOutputHelper output) : base(output)
    {
        behavior = AddServerExecutionCampaignBehavior();
    }

    [Fact]
    public void PlayerExecutingAnotherPlayerClansMember_StartsTheFeudOnBothClans()
    {
        var (playerAId, clanAId) = CreatePlayerClan("PlayerA");
        var (_, clanBId) = CreatePlayerClan("PlayerB");
        var victimId = CreateClanHero(clanBId);

        Server.Call(() => behavior.OnHeroKilled(Get<Hero>(victimId), Get<Hero>(playerAId), KillCharacterAction.KillCharacterActionDetail.Executed));

        var executingSide = ServerFeudData.PlayerClanBloodFeuds[clanAId][clanBId];
        var executedSide = ServerFeudData.PlayerClanBloodFeuds[clanBId][clanAId];
        Assert.Equal((true, 0, 1), (executingSide.HasBloodFeud, executingSide.ExecutionsDoneCount, executingSide.ExecutionsReceivedCount));
        Assert.Equal((true, 1, 0), (executedSide.HasBloodFeud, executedSide.ExecutionsDoneCount, executedSide.ExecutionsReceivedCount));
    }

    [Fact]
    public void PlayerExecutingAnotherPlayerClansMember_PenalizesOnlyTheExecutingLeader()
    {
        // The victim's clan registers first, so only the executing clan's rank puts it first
        var (playerBId, clanBId) = CreatePlayerClan("PlayerB");
        var (playerAId, _) = CreatePlayerClan("PlayerA", connect: true);
        var victimId = CreateClanHero(clanBId);
        var allyClanId = CreateClan();
        var allyLeaderId = CreateClanHero(allyClanId, leads: true);
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        Server.Call(() =>
        {
            // Vanilla penalizes the executing leader with every campaign clan in the victim's kingdom
            using (new AllowedThread())
            {
                foreach (var clanId in new[] { clanBId, allyClanId })
                {
                    Get<Clan>(clanId)._kingdom = Get<Kingdom>(kingdomId);
                    Campaign.Current.CampaignObjectManager.AddClan(Get<Clan>(clanId));
                }
            }
        });
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            behavior.OnHeroKilled(Get<Hero>(victimId), Get<Hero>(playerAId), KillCharacterAction.KillCharacterActionDetail.Executed);

            Assert.True(CharacterRelationManager.GetHeroRelation(Get<Hero>(playerAId), Get<Hero>(allyLeaderId)) < 0);
            Assert.Equal(0, CharacterRelationManager.GetHeroRelation(Get<Hero>(playerBId), Get<Hero>(allyLeaderId)));
        });

        var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
        Assert.Equal((BloodFeudChangeDetail.StartedByPlayerExecuteAHero, 2), (notice.Detail, notice.PenalizedClanCount));
    }

    [Fact]
    public void LordExecutingAPlayerClanMember_StartsAFeudWithThatClan()
    {
        var (playerId, playerClanId) = CreatePlayerClan("ClanLeader", connect: true);
        var memberId = CreateClanHero(playerClanId);
        var lordClanId = CreateClan();
        var lordId = CreateClanHero(lordClanId, leads: true);
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            behavior.OnHeroKilled(Get<Hero>(memberId), Get<Hero>(lordId), KillCharacterAction.KillCharacterActionDetail.Executed);

            Assert.Equal(Campaign.Current.Models.DiplomacyModel.MinRelationLimit, CharacterRelationManager.GetHeroRelation(Get<Hero>(playerId), Get<Hero>(lordId)));
        });

        var feud = ServerFeudData.PlayerClanBloodFeuds[playerClanId][lordClanId];
        Assert.Equal((true, 1, 0), (feud.HasBloodFeud, feud.ExecutionsDoneCount, feud.ExecutionsReceivedCount));
        var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
        Assert.Equal(BloodFeudChangeDetail.StartedByAIExecutePlayerRelative, notice.Detail);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudClanMemberExecuted>());
    }

    [Fact]
    public void PlayerChangingClan_IsSentTheNewClansFeuds()
    {
        var (playerId, _) = CreatePlayerHeroParty("Joiner");
        var newClanId = CreateClan();
        var feudClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var memberId = CreateClanHero(newClanId);
        long executionDateTicks = 0;
        Server.Call(() => executionDateTicks = CampaignTime.DaysFromNow(3).NumTicks);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("Joiner", Clients.First().NetPeer);
        SetFeud(newClanId, feudClanId);
        ServerFeudData.PendingSettlementExecutions[memberId] = new PendingSettlementExecution(feudClanId, executionDateTicks);
        ServerFeudData.PendingSettlementExecutions[CreateClanHero(CreateClan())] = new PendingSettlementExecution(feudClanId, executionDateTicks);

        Server.Call(() =>
        {
            Get<Hero>(playerId).Clan = Get<Clan>(newClanId);

            // The server keeps feuds per player clan, so only clients set vanilla's flag
            Assert.False(Get<Clan>(feudClanId).HasBloodFeudWithPlayer);
        });

        var update = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkUpdateBloodFeuds>());
        Assert.True(update.Feuds[feudClanId].HasBloodFeud);
        // A player entering the clan has none of its countdown notices yet
        var pending = Assert.Single(update.PendingExecutions);
        Assert.Equal((memberId, feudClanId, executionDateTicks), (pending.Key, pending.Value.CapturerClanId, pending.Value.ExecutionDateTicks));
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
            var otherClan = client.GetRegisteredObject<Clan>(otherClanId);
            using (new AllowedThread())
            {
                playerClan.InitMembers();
                hero.Clan = playerClan;
                // Left over from a clan the player was in before
                otherClan.HasBloodFeudWithPlayer = true;
                otherClan.BloodFeudExecutionsDoneCount = 3;
                otherClan.BloodFeudExecutionsReceivedCount = 4;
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
            var otherClan = client.GetRegisteredObject<Clan>(otherClanId);
            Assert.Equal((false, 0, 0), (otherClan.HasBloodFeudWithPlayer, otherClan.BloodFeudExecutionsDoneCount, otherClan.BloodFeudExecutionsReceivedCount));
        });
    }

    [Fact]
    public void LeaderPayingRansom_EndsTheFeudForTheServersBloodMoney()
    {
        var (playerId, feudClanId, feud) = SetUpRansom(gold: 100000);

        Clients.First().Call(() => Clients.First().Resolve<INetwork>().SendAll(new NetworkSettleBloodFeudByRansomPayment(feudClanId, 55000)));
        Server.PumpGameThread();

        Server.Call(() => Assert.Equal(100000 - 55000, Get<Hero>(playerId).Gold));
        Assert.Equal((false, 0, 0), (feud.HasBloodFeud, feud.ExecutionsDoneCount, feud.ExecutionsReceivedCount));
        var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
        Assert.Equal(BloodFeudChangeDetail.SettledByRansomPayment, notice.Detail);
    }

    [Theory]
    // A stale quote, from counts an execution has since changed
    [InlineData(5000, 100000)]
    // The right quote without the gold to pay it
    [InlineData(55000, 1000)]
    public void LeaderPayingRansom_ThatTheServerRefuses_KeepsTheFeudAndTellsThePlayer(int quotedBloodMoney, int gold)
    {
        var (playerId, feudClanId, feud) = SetUpRansom(gold);

        Clients.First().Call(() => Clients.First().Resolve<INetwork>().SendAll(new NetworkSettleBloodFeudByRansomPayment(feudClanId, quotedBloodMoney)));
        Server.PumpGameThread();

        Server.Call(() => Assert.Equal(gold, Get<Hero>(playerId).Gold));
        Assert.Equal((true, 1, 2), (feud.HasBloodFeud, feud.ExecutionsDoneCount, feud.ExecutionsReceivedCount));
        Assert.Single(Server.NetworkSentMessages.GetMessages<SendInformationMessage>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
    }

    [Fact]
    public void RelationRisingToTheEndLevel_EndsThePlayerClansFeud()
    {
        var (playerId, playerClanId) = CreatePlayerClan("Forgiver", connect: true);
        var feudClanId = CreateClan();
        var feudLeaderId = CreateClanHero(feudClanId, leads: true);
        var feud = SetFeud(playerClanId, feudClanId);
        Server.NetworkSentMessages.Clear();

        Server.Call(() => RaiseRelationToFeudEnd(Get<Hero>(playerId), Get<Hero>(feudLeaderId)));

        Assert.False(feud.HasBloodFeud);
        var notice = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
        Assert.Equal(BloodFeudChangeDetail.SettledByRelationIncrease, notice.Detail);
    }

    [Fact]
    public void ClanMemberInAFeudedClansPrison_GetsAPendingExecution_ThatEndsWhenTheTownChangesHands()
    {
        var (_, playerClanId) = CreatePlayerClan("ClanLeader", connect: true);
        var memberId = CreateClanHero(playerClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var captorClan = GameObjectCreator.CreateInitializedObject<Clan>();
            var newOwnerClan = GameObjectCreator.CreateInitializedObject<Clan>();
            Assert.True(Server.ObjectManager.TryGetId(captorClan, out var captorClanId));
            SetFeud(playerClanId, captorClanId);
            Server.NetworkSentMessages.Clear();

            var settlement = ImprisonInTown(member, captorClan);
            behavior.OnPrisonersChangedInSettlement(settlement, null, member, false);
            // A later prisoner change keeps the running countdown instead of restarting it
            behavior.OnPrisonersChangedInSettlement(settlement, null, member, false);

            var pending = ServerFeudData.PendingSettlementExecutions[memberId];
            long executionDateTicks = CampaignTime.DaysFromNow(ExecutionCampaignBehavior.DaysTillBloodFeudExecutionInSettlement).NumTicks;
            Assert.Equal((captorClanId, executionDateTicks), (pending.CapturerClanId, pending.ExecutionDateTicks));
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionStarted>());
            Assert.False(CanBeReleased(member));

            using (new AllowedThread())
            {
                settlement.Town.OwnerClan = newOwnerClan;
            }
            behavior.OnSettlementOwnerChanged(settlement, false, null, null, null, ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail.Default);

            Assert.Empty(ServerFeudData.PendingSettlementExecutions);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionCancelled>());
            Assert.True(CanBeReleased(member));
        });
    }

    [Theory]
    [InlineData(false)]
    // Executions between two player clans are never automatic
    [InlineData(true)]
    public void ClanMemberInAFeudedClansPrison_GetsAPendingExecutionOnlyFromAnAIClan(bool townOwnerIsPlayerClan)
    {
        var (_, playerClanId) = CreatePlayerClan("ClanLeader", connect: true);
        var memberId = CreateClanHero(playerClanId);
        var captorClanId = townOwnerIsPlayerClan ? CreatePlayerClan("JailerClanLeader").clanId : CreateClan();
        SetFeud(playerClanId, captorClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var settlement = ImprisonInTown(member, Get<Clan>(captorClanId));

            behavior.OnPrisonersChangedInSettlement(settlement, null, member, false);

            Assert.Equal(!townOwnerIsPlayerClan, ServerFeudData.PendingSettlementExecutions.ContainsKey(memberId));
            Assert.Equal(townOwnerIsPlayerClan, CanBeReleased(member));
        });
    }

    [Theory]
    // Another clan of the prison owner's kingdom keeps its countdown
    [InlineData(true, true, false, "pending")]
    // A pending clan whose feud ended hands it to a feuded prison owner
    [InlineData(true, false, true, "owner")]
    // A pending clan of another faction can't carry it out, and a prison owner without a feud doesn't start one
    [InlineData(false, true, false, null)]
    public void ResolveExecutorClan_KeepsThePendingClanOnlyWhileItCanStillExecute(bool pendingClanInOwnersKingdom, bool feudWithPendingClan, bool feudWithOwner, string? expectedExecutor)
    {
        var (_, playerClanId) = CreatePlayerClan("ClanLeader");
        var memberId = CreateClanHero(playerClanId);
        var ownerClanId = CreateClan();
        var pendingClanId = CreateClan();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        if (feudWithPendingClan) SetFeud(playerClanId, pendingClanId);
        if (feudWithOwner) SetFeud(playerClanId, ownerClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var ownerClan = Get<Clan>(ownerClanId);
            var pendingClan = Get<Clan>(pendingClanId);
            if (pendingClanInOwnersKingdom)
            {
                using (new AllowedThread())
                {
                    ownerClan._kingdom = Get<Kingdom>(kingdomId);
                    pendingClan._kingdom = Get<Kingdom>(kingdomId);
                }
            }
            ImprisonInTown(member, ownerClan);
            var playerClans = Server.Resolve<IBloodFeudPlayerClanInterface>().GroupPlayersByCurrentClan();
            Assert.True(playerClans.TryGet(Get<Clan>(playerClanId), out var playerClan));

            var executorClan = Server.Resolve<IBloodFeudSettlementExecutionInterface>()
                .ResolveExecutorClan(playerClans, playerClan, member, pendingClan);

            var expectedClan = expectedExecutor switch
            {
                "pending" => pendingClan,
                "owner" => ownerClan,
                _ => null,
            };
            Assert.Equal(expectedClan, executorClan);
        });
    }

    [Fact]
    public void PendingSettlementExecution_WhoseCapturerClanWasDestroyed_IsCancelled()
    {
        var (_, playerClanId) = CreatePlayerClan("ClanLeader", connect: true);
        var memberId = CreateClanHero(playerClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var captorClan = Clan.CreateClan("CaptorClan");
            Assert.True(Server.ObjectManager.TryGetId(captorClan, out var captorClanId));
            // Held in an unfeuded clan's town, so the destroyed clan leaves no fiefs to hand over and nobody takes over the countdown
            ImprisonInTown(member, GameObjectCreator.CreateInitializedObject<Clan>());
            SetFeud(playerClanId, captorClanId);
            SetPendingSettlementExecution(memberId, captorClanId, executionInDays: 3);
            Server.NetworkSentMessages.Clear();

            DestroyClanAction.Apply(captorClan);

            Assert.Empty(ServerFeudData.PendingSettlementExecutions);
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
        var (_, playerClanId) = CreatePlayerClan("ClanLeader");
        var memberId = CreateClanHero(playerClanId);
        var captorClanId = CreateClan();
        CreateClanHero(captorClanId, leads: true);
        SetFeud(playerClanId, captorClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            ImprisonInTown(member, Get<Clan>(captorClanId));
            SetPendingSettlementExecution(memberId, captorClanId, executionInDays);

            behavior.DailyTickHero(member);

            Assert.Equal(survives, member.IsAlive);
            Assert.Equal(survives, ServerFeudData.PendingSettlementExecutions.ContainsKey(memberId));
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
        var (_, playerClanId) = CreatePlayerClan("ClanLeader");
        var captorClanId = captorIsPlayerClan ? CreatePlayerClan("CaptorClanLeader").clanId : CreateClan();
        var memberId = CreateClanHero(playerClanId);
        SetFeud(playerClanId, captorClanId, hasBloodFeud);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            using var random = new RandomFloatScope(0.5f);
            var member = Get<Hero>(memberId);
            var captorParty = CreateClanParty(Get<Clan>(captorClanId), leads: !captorIsPlayerClan);
            TakePrisonerAction.Apply(captorParty.Party, member);
            // Ten days in a feuding captor's hands make vanilla's chance certain
            member.CaptivityStartTime = CampaignTime.DaysFromNow(-10);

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
        var playerClanId = CreateClan();
        var captorClanId = captorIsPlayerClan ? CreatePlayerClan("CaptorClanLeader").clanId : CreateClan();
        // Relations stay at 0, so only the feud makes the execution certain
        SetFeud(playerClanId, captorClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope(players: true);
            var player = Get<Hero>(playerId);
            var playerParty = Get<MobileParty>(playerPartyId);
            var playerClan = Get<Clan>(playerClanId);
            var captorParty = CreateClanParty(Get<Clan>(captorClanId), leads: false);
            using (new AllowedThread())
            {
                player.Clan = playerClan;
                playerClan.SetLeader(player);
                playerParty.MemberRoster.AddToCounts(player.CharacterObject, 1);
                player.PartyBelongedTo = playerParty;
            }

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
        var (_, playerClanId) = CreatePlayerClan("ClanLeader");
        var feudClanId = CreateClan();
        CreateClanHero(feudClanId, leads: true);
        var lordId = CreateClanHero(feudClanId);
        SetFeud(playerClanId, feudClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var lord = Get<Hero>(lordId);
            var clanParty = CreateClanParty(Get<Clan>(playerClanId), leads: false);

            TakePrisonerAction.Apply(clanParty.Party, lord);

            Assert.Equal(new[] { lordId }, ServerFeudData.HeroesPendingMapEventEndExecution);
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
        var (leaderId, playerClanId) = CreatePlayerClan("ClanLeader");
        var feudClanId = CreateClan();
        var feudLeaderId = CreateClanHero(feudClanId, leads: true);
        var lordId = CreateClanHero(feudClanId);
        SetFeud(playerClanId, feudClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var lord = Get<Hero>(lordId);
            var clanParty = CreateClanParty(Get<Clan>(playerClanId), leads: false);
            TakePrisonerAction.Apply(clanParty.Party, lord);

            RaiseRelationToFeudEnd(Get<Hero>(leaderId), Get<Hero>(feudLeaderId));
            using (new RandomFloatScope(0f))
            {
                behavior.QuarterHourlyTick();
            }

            Assert.True(lord.IsAlive);
            Assert.True(CanBeReleased(lord));
        }, ObituaryDisabled);
        Server.PumpGameThread();
    }

    [Fact]
    public void ClanPartyLeaderMovingToAnotherFeudingPlayerClan_StillExecutesTheirPrisonerAfterTheBattle()
    {
        var (_, oldClanId) = CreatePlayerClan("OldClanLeader");
        var (_, newClanId) = CreatePlayerClan("NewClanLeader");
        var feudClanId = CreateClan();
        CreateClanHero(feudClanId, leads: true);
        var lordId = CreateClanHero(feudClanId);
        SetFeud(oldClanId, feudClanId);
        SetFeud(newClanId, feudClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var lord = Get<Hero>(lordId);
            var clanParty = CreateClanParty(Get<Clan>(oldClanId), leads: false);
            TakePrisonerAction.Apply(clanParty.Party, lord);

            clanParty.LeaderHero.Clan = Get<Clan>(newClanId);
            using (new RandomFloatScope(0f))
            {
                behavior.QuarterHourlyTick();
            }

            Assert.False(lord.IsAlive);
        }, ObituaryDisabled);
        Server.PumpGameThread();
    }

    [Fact]
    public void ClanMemberHeldByAFeudedClansParty_CantBeReleasedUntilTheFeudEnds()
    {
        var (_, playerClanId) = CreatePlayerClan("ClanLeader");
        var memberId = CreateClanHero(playerClanId);
        var feudClanId = CreateClan();

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var feudParty = CreateClanParty(Get<Clan>(feudClanId), leads: false);
            TakePrisonerAction.Apply(feudParty.Party, member);
            var feud = SetFeud(playerClanId, feudClanId);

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
        var (_, playerClanId) = CreatePlayerClan("ClanLeader");
        var donorClanId = donorIsPlayerClan ? CreatePlayerClan("DonorClanLeader").clanId : CreateClan();
        var memberId = CreateClanHero(playerClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var donorParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            using (new AllowedThread())
            {
                donorParty.ActualClan = Get<Clan>(donorClanId);
            }
            var settlement = ImprisonInTown(member, GameObjectCreator.CreateInitializedObject<Clan>());
            SetFeud(playerClanId, donorClanId);
            var donated = new FlattenedTroopRoster();
            donated.Add(member.CharacterObject, 1);

            behavior.OnPrisonerDonatedToSettlement(donorParty, donated, settlement);
        });

        ServerFeudData.PendingSettlementExecutions.TryGetValue(memberId, out var pending);
        Assert.Equal(donorIsPlayerClan ? null : donorClanId, pending?.CapturerClanId);
    }

    [Fact]
    public void ClanMemberMovingToAPlayerClanWithoutTheFeud_EndsTheirPendingSettlementExecution()
    {
        var (_, oldClanId) = CreatePlayerClan("OldClanLeader", connect: true);
        var (_, newClanId) = CreatePlayerClan("NewClanLeader");
        var memberId = CreateClanHero(oldClanId);

        Server.Call(() =>
        {
            using var options = new ExecutionOptionsScope();
            var member = Get<Hero>(memberId);
            var captorClan = GameObjectCreator.CreateInitializedObject<Clan>();
            Assert.True(Server.ObjectManager.TryGetId(captorClan, out var captorClanId));
            ImprisonInTown(member, captorClan);
            SetFeud(oldClanId, captorClanId);
            SetPendingSettlementExecution(memberId, captorClanId, executionInDays: 3);
            Server.NetworkSentMessages.Clear();

            member.Clan = Get<Clan>(newClanId);

            Assert.False(ServerFeudData.PendingSettlementExecutions.ContainsKey(memberId));
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkNotifyBloodFeudSettlementExecutionCancelled>());
            Assert.True(CanBeReleased(member));
        });
    }

    // The server prices this feud at 5000 + 50000 for the one execution the player clan is behind
    private (string playerId, string feudClanId, BloodFeudData feud) SetUpRansom(int gold)
    {
        var (playerId, playerClanId) = CreatePlayerClan("Payer", connect: true);
        var feudClanId = CreateClan();
        CreateClanHero(feudClanId, leads: true);
        var feud = SetFeud(playerClanId, feudClanId);
        feud.ExecutionsDoneCount = 1;
        feud.ExecutionsReceivedCount = 2;
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                Get<Hero>(playerId).Gold = gold;
            }
        });
        Server.NetworkSentMessages.Clear();

        return (playerId, feudClanId, feud);
    }

    // A player hero leading a clan of their own
    private (string heroId, string clanId) CreatePlayerClan(string controllerId, bool connect = false)
    {
        var (heroId, _) = CreatePlayerHeroParty(controllerId);
        var clanId = CreateClan();
        CreateClanHero(clanId, leads: true, heroId);
        if (connect) Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, Clients.First().NetPeer);
        return (heroId, clanId);
    }

    private string CreateClan()
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                Get<Clan>(clanId).InitMembers();
            }
        });
        return clanId;
    }

    private string CreateClanHero(string clanId, bool leads = false, string? heroId = null)
    {
        heroId ??= TestEnvironment.CreateRegisteredObject<Hero>();
        Server.Call(() =>
        {
            var hero = Get<Hero>(heroId);
            var clan = Get<Clan>(clanId);
            using (new AllowedThread())
            {
                hero.Clan = clan;
                if (leads) clan.SetLeader(hero);
            }
        });
        return heroId;
    }

    // Only inside Server.Call: a party of the clan whose leader is a fresh hero of that clan
    private static MobileParty CreateClanParty(Clan clan, bool leads)
    {
        var party = GameObjectCreator.CreateInitializedObject<MobileParty>();
        using (new AllowedThread())
        {
            party.ActualClan = clan;
            party.LeaderHero.Clan = clan;
            if (leads) clan.SetLeader(party.LeaderHero);
        }
        return party;
    }

    private BloodFeudData SetFeud(string playerClanId, string clanId, bool hasBloodFeud = true)
    {
        var feud = new BloodFeudData { HasBloodFeud = hasBloodFeud };
        var feuds = ServerFeudData.PlayerClanBloodFeuds;
        if (!feuds.TryGetValue(playerClanId, out var clanFeuds))
        {
            clanFeuds = new();
            feuds[playerClanId] = clanFeuds;
        }
        clanFeuds[clanId] = feud;
        return feud;
    }

    // Only inside Server.Call, the date needs the campaign clock
    private void SetPendingSettlementExecution(string heroId, string capturerClanId, int executionInDays)
    {
        ServerFeudData.PendingSettlementExecutions[heroId] = new PendingSettlementExecution(capturerClanId, CampaignTime.DaysFromNow(executionInDays).NumTicks);
    }

    private void RaiseRelationToFeudEnd(Hero playerClanLeader, Hero feudLeader)
    {
        CharacterRelationManager.SetHeroRelation(playerClanLeader, feudLeader, ExecutionCampaignBehavior.BloodFeudEndRelationLevel);
        behavior.OnHeroRelationChanged(playerClanLeader, feudLeader, 0, false, ChangeRelationAction.ChangeRelationDetail.Default, playerClanLeader, feudLeader);
    }

    private bool CanBeReleased(Hero hero)
    {
        bool canBeReleased = true;
        behavior.CanHeroBeReleased(hero, ref canBeReleased);
        return canBeReleased;
    }

    private T Get<T>(string id) where T : class => Server.GetRegisteredObject<T>(id);

    // Only inside Server.Call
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
