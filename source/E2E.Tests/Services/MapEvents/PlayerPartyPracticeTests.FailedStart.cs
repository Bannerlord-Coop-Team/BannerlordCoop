using Common.Util;
using Coop.Core.Server.Services.Time.Messages;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Registry.Auto;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Services.MapEvents;

// Both players accepted, but creating their battle fails partway.
public partial class PlayerPartyPracticeTests
{
    public enum FailedStep { HealthRecordThrows, StartListenerThrows, CommitThrows, CommitIsAborted }

    [Theory]
    [InlineData(FailedStep.HealthRecordThrows)]
    [InlineData(FailedStep.StartListenerThrows)]
    [InlineData(FailedStep.CommitThrows)]
    [InlineData(FailedStep.CommitIsAborted)]
    public void PracticeBattle_ThatFailsWhileItStarts_TellsBothPlayers_AndLeavesNothingBehind(FailedStep step)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var players = (InitiatorId: GetMobilePartyId(Server, initiatorPartyId), ResponderId: GetMobilePartyId(Server, responderPartyId));
        var followerId = AttachAiFollower(players.ResponderId);
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);
        SetServerTime(TimeControlEnum.Play_1x);
        Server.NetworkSentMessages.Clear();

        using (var guard = new EndlessEndGuard())
        using (FailStep(step, responderPartyId))
        {
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);
            Assert.False(guard.EndedForever, "Ending the failed battle never returns, so the server freezes.");
        }
        TestEnvironment.PumpAndFlush();

        AssertPracticeBattleUnavailable(sessionId, initiatorPartyId, responderPartyId, client1, client2);
        AssertFailedBattleIsGoneEverywhere(players.InitiatorId, players.ResponderId, followerId);
        Server.Call(() =>
        {
            Assert.Empty(Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth);
            // Both players were busy for a moment, which pauses the game and blocks fast forward.
            Assert.Equal(TimeControlEnum.Play_1x, Server.Resolve<ITimeControlInterface>().GetTimeControl());
        });
        Assert.Equal(0, Server.NetworkSentMessages.GetMessages<NetworkMapEventLockChanged>().Last().PlayersInMapEvent);
        // Nothing of the failed start is in the way of the next one.
        StartPracticeBattle(players);
    }

    [Fact]
    public void PracticeBattle_ThatCannotBeRegistered_TellsBothPlayers_AndPutsNobodyInIt()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var players = (InitiatorId: GetMobilePartyId(Server, initiatorPartyId), ResponderId: GetMobilePartyId(Server, responderPartyId));
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);
        TakeTheIdOfTheNextBattle();

        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);
        TestEnvironment.PumpAndFlush();

        AssertPracticeBattleUnavailable(sessionId, initiatorPartyId, responderPartyId, client1, client2);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCreateInstance<MapEvent>>());
        Server.Call(() => Assert.Empty(Campaign.Current.MapEventManager.MapEvents));
        AssertHealthRecords();
        StartPracticeBattle(players);
    }

    // The next battle on the server then can't be registered.
    private void TakeTheIdOfTheNextBattle() => Server.Call(() =>
    {
        var other = ObjectHelper.SkipConstructor<MapEvent>();
        // Registering the other object takes one number itself.
        var nextNumber = Server.ObjectManager.GetUniqueTypeId(other) + 2;
        Assert.True(Server.ObjectManager.AddExisting($"{nameof(MapEvent)}_{AutoRegistryFactory.CreatedIdPrefix}{nextNumber}", other));
    });

    private void AssertFailedBattleIsGoneEverywhere(params string[] partyIds)
    {
        // The clients were told of the battle before it failed.
        var failedBattleId = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCreateInstance<MapEvent>>()).InstanceId;
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.False(instance.ObjectManager.Contains(failedBattleId));
                Assert.Empty(Campaign.Current.MapEventManager.MapEvents);
                var barrier = instance.Resolve<IMapEventInitializationBarrier>();
                foreach (var partyId in partyIds)
                {
                    var party = instance.GetRegisteredObject<MobileParty>(partyId).Party;
                    Assert.Null(party.MapEventSide);
                    Assert.False(barrier.IsPartyPending(party));
                }
            });
        }
    }

    private void SetServerTime(TimeControlEnum mode) => Server.Call(() =>
    {
        var time = Server.Resolve<ITimeControlInterface>();
        time.ServerSetTimeControl(mode);
        Assert.Equal(mode, time.GetTimeControl());
    });

    private IDisposable FailStep(FailedStep step, string responderPartyId)
    {
        // The initiator is in the battle already when the responder's health is recorded.
        PartyBase responder = null!;
        Server.Call(() => responder = Server.GetRegisteredObject<PartyBase>(responderPartyId));
        return step switch
        {
            FailedStep.HealthRecordThrows => FailHealthRecord(responder),
            FailedStep.StartListenerThrows => new ThrowingMethodsScope(
                AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))),
            FailedStep.CommitThrows => new ThrowingMethodsScope(AbortedCommit.Commit),
            _ => new AbortedCommit(),
        };
    }

    /// <summary>Makes the server abort the battle when it commits it.</summary>
    private sealed class AbortedCommit : IDisposable
    {
        public static readonly MethodInfo Commit =
            AccessTools.Method(typeof(MapEventInitializationBarrier), nameof(MapEventInitializationBarrier.CommitServer));

        private readonly Harmony harmony = new($"aborted-practice-commit-{Guid.NewGuid()}");

        public AbortedCommit() => harmony.Patch(Commit, prefix: new HarmonyMethod(typeof(AbortedCommit), nameof(RemoveComponent)));

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        // The real commit aborts a battle whose component it can't name.
        private static void RemoveComponent(MapEvent mapEvent, IObjectManager ___objectManager)
            => ___objectManager.Remove(mapEvent.Component);
    }

    /// <summary>Stops the end of a battle that would go on forever, so the test fails instead of hanging.</summary>
    private sealed class EndlessEndGuard : IDisposable
    {
        private const int FarMorePartiesThanTheBattleHas = 100;

        private static int endedParties;

        private readonly Harmony harmony = new($"endless-battle-end-{Guid.NewGuid()}");

        public EndlessEndGuard()
        {
            endedParties = 0;
            harmony.Patch(AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.HandleMapEventEndForPartyInternal)),
                prefix: new HarmonyMethod(typeof(EndlessEndGuard), nameof(CountEndedParty)) { priority = Priority.First });
        }

        public bool EndedForever => endedParties >= FarMorePartiesThanTheBattleHas;

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        private static void CountEndedParty()
        {
            endedParties++;
            if (endedParties >= FarMorePartiesThanTheBattleHas) throw new InvalidOperationException("The battle's end goes on forever.");
        }
    }
}
