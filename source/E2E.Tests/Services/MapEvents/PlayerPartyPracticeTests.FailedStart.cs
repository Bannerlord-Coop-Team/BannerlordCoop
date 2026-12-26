using Coop.Core.Server.Services.Time.Messages;
using GameInterface.CoopSessionData;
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
        Server.Call(() =>
        {
            Assert.Null(Server.GetRegisteredObject<MobileParty>(followerId).MapEvent);
            Assert.Empty(Campaign.Current.MapEventManager.MapEvents);
            Assert.Empty(Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth);
            // Both players were busy for a moment, which pauses the game and blocks fast forward.
            Assert.Equal(TimeControlEnum.Play_1x, Server.Resolve<ITimeControlInterface>().GetTimeControl());
        });
        Assert.Equal(0, Server.NetworkSentMessages.GetMessages<NetworkMapEventLockChanged>().Last().PlayersInMapEvent);
        // Nothing of the failed start is in the way of the next one.
        StartPracticeBattle(players);
    }

    // The cleanup of an ended battle can let a party go without giving its health back, so its record is still open.
    [Fact]
    public void RecordOfAnEarlierPracticeBattle_SurvivesAFailedStart_AndIsGivenBackAfterTheNextBattle()
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        Server.Call(() => Server.Resolve<IPracticeBattleHealth>().Remember(Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party));
        SetHealth(new PartyHealth(HeroHitPoints: 40, WoundedTroops: 4), troopId, new[] { players.InitiatorId });

        using (var failingStart = new FailingStart(FailedStep.CommitIsAborted))
        {
            failingStart.Install();
            Server.Call(() => Assert.Null(Server.Resolve<IPracticeBattleService>().Start(
                Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party,
                Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party)), MapEventDisabledMethods);
            Assert.True(FailingStart.ReachedStep);
        }
        TestEnvironment.PumpAndFlush();
        AssertHealthRecords(players.InitiatorId);

        LeaveAsLeader(StartPracticeBattle(players));

        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
        AssertHealthRecords();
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
        private static int recordedParties;
        private static int endedParties;

        private readonly Harmony harmony = new($"failing-practice-start-{Guid.NewGuid()}");

        public static bool ReachedStep { get; private set; }
        public static bool EndedForever => endedParties >= FarMorePartiesThanTheBattleHas;

        public FailingStart(FailedStep step)
        {
            failedStep = step;
            recordedParties = 0;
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

        // Both leaders are in the battle by then, and the third party, the follower, is the one that fails.
        private static void FailRecord()
        {
            if (failedStep == FailedStep.HealthRecordThrows && ++recordedParties == 3) Throw();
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
