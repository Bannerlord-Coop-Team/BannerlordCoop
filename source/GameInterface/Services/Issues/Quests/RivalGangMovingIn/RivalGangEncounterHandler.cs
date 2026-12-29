using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Alleys.Messages;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Delivers the server's instructions to the owner and reports alley attacks to the quest.</summary>
internal sealed class RivalGangEncounterHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnerResolver owners;
    private readonly IIssueConversationGuard conversations;
    private readonly IRivalGangMission mission;
    private readonly IOutcomeDispatcher dispatcher;

    public RivalGangEncounterHandler(IMessageBroker broker, IIssueResolver issues, IIssueOwnerResolver owners,
        IIssueConversationGuard conversations, IRivalGangMission mission, IOutcomeDispatcher dispatcher, IQuestFeatureFlag feature)
    {
        this.broker = broker;
        this.issues = issues;
        this.owners = owners;
        this.conversations = conversations;
        this.mission = mission;
        this.dispatcher = dispatcher;
        if (!feature.IsEnabled) return;
        broker.Subscribe<NetworkRivalGangBattle>(Receive);
        broker.Subscribe<AlleyGangAttacked>(Attacked);
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkRivalGangBattle>(Receive);
        broker.Unsubscribe<AlleyGangAttacked>(Attacked);
    }

    private void Attacked(MessagePayload<AlleyGangAttacked> payload)
    {
        var attack = payload.What;
        dispatcher.RunAsOwner<Quest>(attack.Player, quest =>
        {
            if (quest._isReadyToBeFinalized) return;
            if (attack.GangLeader == quest._rivalGangLeader) quest.OnPlayerAttackedRivalGangAlley();
            else if (attack.GangLeader == quest.QuestGiver) quest.OnPlayerAttackedQuestGiverAlley();
        });
    }

    private void Receive(MessagePayload<NetworkRivalGangBattle> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() => conversations.RunInOrder(() => Apply(data), data.IssueOwnerId),
            context: nameof(RivalGangEncounterHandler));
    }

    private void Apply(NetworkRivalGangBattle data)
    {
        if (!issues.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
            !(issue.IssueQuest is Quest quest) || !quest.IsOngoing || !owners.IsLocalOwner(issue)) return;

        switch ((RivalGangNotice)data.Notice)
        {
            case RivalGangNotice.Refused:
                mission.ReturnToTown(quest);
                break;
            case RivalGangNotice.Fight:
                mission.Open(quest, data);
                break;
            case RivalGangNotice.HandIn:
                var henchman = quest._allyGangLeaderHenchmanHero;
                if (henchman == null) return;
                // A town hosted by another player cannot spawn this quest's private visitor.
                quest.AddQuestGiverGangLeaderOnSuccessDialogFlow();
                CampaignMapConversation.OpenConversation(
                    new ConversationCharacterData(CharacterObject.PlayerCharacter, null, noHorse: true, noWeapon: true),
                    new ConversationCharacterData(henchman.CharacterObject, null, noHorse: true, noWeapon: true));
                break;
        }
    }
}
