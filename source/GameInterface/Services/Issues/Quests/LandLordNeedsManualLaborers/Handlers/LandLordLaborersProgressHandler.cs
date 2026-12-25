using Common;
using Common.Logging;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Messages;
using Serilog;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Handlers;

/// <summary>Applies the server's prisoner count and the headman's offer on the owner's client.</summary>
internal class LandLordLaborersProgressHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandLordLaborersProgressHandler>();

    private readonly IMessageBroker broker;
    private readonly IIssueResolver resolver;
    private readonly IIssueConversationGuard conversationGuard;

    public LandLordLaborersProgressHandler(IMessageBroker broker, IIssueResolver resolver, IIssueConversationGuard conversationGuard)
    {
        this.broker = broker;
        this.resolver = resolver;
        this.conversationGuard = conversationGuard;
        broker.Subscribe<NetworkLandLordLaborersProgress>(Handle);
    }

    public void Dispose() => broker.Unsubscribe<NetworkLandLordLaborersProgress>(Handle);

    private void Handle(MessagePayload<NetworkLandLordLaborersProgress> payload)
    {
        if (ModInformation.IsServer) return;
        var data = payload.What;

        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!resolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
                !(issue.IssueQuest is Quest quest))
            {
                Logger.Warning("Found no manual laborers quest for {issue}, skipping its delivery progress", data.IssueId);
                return;
            }

            var profitShared = data.ShareProfit && !quest._shareProfit;
            using (new AllowedThread())
            using (new QuestJournalReplay())
            {
                quest._deliveredPrisonerCount = data.Delivered;
                quest._rewardGold = data.RewardGold;
                quest._playerReachedMaximumAmount = data.ReachedMaximum;
                quest._counterOfferGiven = data.CounterOfferGiven;
                quest._shareProfit = data.ShareProfit;

                // Vanilla's OnDoneClicked updates the progress row and its reward the same way
                if (quest._questProgressLogTest != null)
                {
                    quest._questProgressLogTest.UpdateCurrentProgress(data.Delivered);
                    quest._questProgressLogTest.TaskName?.SetTextVariable("TOTAL_REWARD", data.RewardGold);
                }
            }

            // The log of vanilla's ShareTheProfit, added here so the owner's journal mirrors it to the server
            if (profitShared) quest.AddLog(quest.PlayerSharedTheProfitWithHeadManLogText);
        }, data.IssueOwnerId), context: nameof(LandLordLaborersProgressHandler));
    }
}
