using Common.Network;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Start;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Services.MapEvents;

// When a battle is marked as practice, and whose mission counts as one.
public partial class PlayerPartyPracticeTests
{
    [Fact]
    public void PracticeBattle_IsAlreadyMarkedWhenItPublishesPlayerJoinedBattle()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var markedWhenPublished = new List<bool>();
        Server.Call(() =>
        {
            // Reinforcement starts from this, published as the battle starts, so the mark must already be on it.
            var practiceBattleRegistry = Server.Resolve<IPracticeBattleRegistry>();
            var broker = Server.Resolve<IMessageBroker>();
            // The broker holds subscriptions weakly, so this reference keeps it alive until it is removed.
            Action<MessagePayload<PlayerJoinedBattle>> recordMark = payload =>
                markedWhenPublished.Add(practiceBattleRegistry.IsPractice(payload.Who as MapEvent));
            broker.Subscribe(recordMark);
            try
            {
                Assert.NotNull(Server.Resolve<IPracticeBattleService>().Start(
                    Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId)));
            }
            finally
            {
                broker.Unsubscribe(recordMark);
            }
        }, MapEventDisabledMethods);

        Assert.Equal(new[] { true }, markedWhenPublished);
    }

    [Fact]
    public void PracticeBattle_StartedOnAnUninvolvedClient_IsMarkedThereWithoutPullingItIn()
    {
        var (_, bystander, initiatorPartyId, bystanderPartyId) = CreateTwoPlayerParties();
        // The responder's player has no client here, so the second client controls neither party in the battle.
        var responderPartyId = GetPartyBaseId(Server, CreatePlayerHeroParty("PracticeResponder").partyId);
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        SetMainParty(bystander, bystanderPartyId);

        string mapEventId = null!;
        Server.Call(() =>
        {
            mapEventId = Server.Resolve<IPracticeBattleService>().Start(
                Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId));
            Assert.NotNull(mapEventId);
            Server.Resolve<INetwork>().SendAll(
                new NetworkPlayerPartyBattleStarted("practice", initiatorPartyId, responderPartyId, mapEventId));
        }, MapEventDisabledMethods);
        bystander.PumpGameThread();

        // Marked before this player ever asks to help, and neither side holds its party.
        foreach (var instance in new[] { bystander, Server })
        {
            Assert.True(IsPracticeBattle(instance, mapEventId));
            instance.Call(() => Assert.Null(instance.GetRegisteredObject<PartyBase>(bystanderPartyId).MapEventSide));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PracticeMissionOfOnePlayer_IsNotTouchedByTheOrdinaryMissionOfAnother(bool firstClientPractices)
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));
        var practicing = firstClientPractices ? Clients.First() : Clients.Last();
        var other = firstClientPractices ? Clients.Last() : Clients.First();

        EnterMission(practicing, practiceId);
        EnterMission(other, ordinaryId);
        Assert.True(IsInPracticeMission(practicing));
        Assert.False(IsInPracticeMission(other));

        LeaveMission(other, ordinaryId);
        Assert.True(IsInPracticeMission(practicing));

        LeaveMission(practicing, practiceId);
        Assert.False(IsInPracticeMission(practicing));
    }

    [Fact]
    public void PracticeMission_OutlastsTheEndOfAnotherBattle_ButNotTheNextMission()
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));
        var client = Clients.First();

        EnterMission(client, practiceId);
        LeaveMission(client, ordinaryId);
        Assert.True(IsInPracticeMission(client));

        EnterMission(client, ordinaryId);
        Assert.False(IsInPracticeMission(client));
    }

    private static bool IsInPracticeMission(EnvironmentInstance client)
    {
        var isPractice = false;
        client.Call(() => isPractice = client.Resolve<IPracticeMissionTracker>().IsInPracticeMission);
        return isPractice;
    }
}
