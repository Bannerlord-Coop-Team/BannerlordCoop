using Common.Util;
using Coop.Core.Server.Services.Time.Messages;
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

        using (var failingStart = new FailingStart(step))
        {
            failingStart.Install();
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);
            Assert.True(FailingStart.ReachedStep);
            Assert.False(FailingStart.EndedForever, "Ending the failed battle never returns, so the server freezes.");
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

    /// <summary>Makes the server fail one step of creating a battle, and stops an end that would go on forever.</summary>
    private sealed class FailingStart : IDisposable
    {
        private const int FarMorePartiesThanTheBattleHas = 100;

        private static FailedStep failedStep;
        private static int recordedLeaders;
        private static int endedParties;

        private readonly Harmony harmony = new($"failing-practice-start-{Guid.NewGuid()}");

        public static bool ReachedStep { get; private set; }
        public static bool EndedForever => endedParties >= FarMorePartiesThanTheBattleHas;

        public FailingStart(FailedStep step)
        {
            failedStep = step;
            recordedLeaders = 0;
            endedParties = 0;
            ReachedStep = false;
        }

        // Not in the constructor, so a patch that throws still leaves an object to dispose, which takes the others off.
        public void Install()
        {
            Patch(AccessTools.Method(typeof(PracticeBattleHealth), nameof(PracticeBattleHealth.Remember)), nameof(FailRecord));
            Patch(AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted)), nameof(FailStart));
            Patch(AccessTools.Method(typeof(MapEventInitializationBarrier), nameof(MapEventInitializationBarrier.CommitServer)), nameof(FailCommit));
            Patch(AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.HandleMapEventEndForPartyInternal)), nameof(StopEndlessEnd));
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        private void Patch(MethodInfo method, string prefix)
            => harmony.Patch(method, prefix: new HarmonyMethod(typeof(FailingStart), prefix) { priority = Priority.First });

        // The first leader is in the battle by then, and the second one fails.
        private static void FailRecord(PartyBase party)
        {
            if (failedStep == FailedStep.HealthRecordThrows && party.MobileParty.AttachedTo == null && ++recordedLeaders == 2) Throw();
        }

        private static void FailStart()
        {
            if (failedStep == FailedStep.StartListenerThrows) Throw();
        }

        private static void FailCommit(MapEvent mapEvent, IObjectManager ___objectManager)
        {
            if (failedStep == FailedStep.CommitThrows) Throw();
            if (failedStep != FailedStep.CommitIsAborted) return;

            // The real commit aborts a battle whose component it can't name.
            ReachedStep = true;
            ___objectManager.Remove(mapEvent.Component);
        }

        private static void StopEndlessEnd()
        {
            if (++endedParties >= FarMorePartiesThanTheBattleHas) throw new InvalidOperationException("The battle's end goes on forever.");
        }

        private static void Throw()
        {
            ReachedStep = true;
            throw new InvalidOperationException("Test failure while the battle starts.");
        }
    }
}
