using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Messages;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.TroopRosters.Interfaces;
using Helpers;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Handlers;

internal interface ILandLordPrisonerDeliveries
{
    /// <summary>Client only: names the prisoners the owner's next prisoner screen commit hands to the landowner.</summary>
    void RequestDelivery(Quest quest, TroopRoster deliveredPrisoners);
}

/// <summary>
/// Counts the prisoners handed to the landowner on the server. The owner's client names them right before the
/// prisoner screen's commit, which takes them out of the owner's prison roster. The server pays for those the
/// commit took, so a refused commit or a changed roster pays nothing.
/// </summary>
internal class LandLordPrisonerDeliveryHandler : IHandler, ILandLordPrisonerDeliveries
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandLordPrisonerDeliveryHandler>();

    // Vanilla's OnDoneClicked pays five times each prisoner's ransom value
    private const float PrisonerValueMultiplier = 5f;

    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly ITroopRosterInterface rosters;
    private readonly ILandLordNeedsManualLaborersProgress progress;

    // Game thread only. Each owner's named prisoners wait for their commit, the next one the server applies.
    private readonly Dictionary<NetPeer, PendingDelivery> pending = new();

    private sealed class PendingDelivery
    {
        public Quest Quest;
        public Hero Owner;
        public MobileParty Party;
        public Dictionary<CharacterObject, (int Named, int Held)> Prisoners;
    }

    public LandLordPrisonerDeliveryHandler(
        IMessageBroker broker,
        INetwork network,
        IObjectManager objectManager,
        IIssueResolver issueResolver,
        IIssueOwnerResolver ownerResolver,
        ITroopRosterInterface rosters,
        ILandLordNeedsManualLaborersProgress progress)
    {
        this.broker = broker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.ownerResolver = ownerResolver;
        this.rosters = rosters;
        this.progress = progress;
        broker.Subscribe<RequestLandLordPrisonerDelivery>(Handle_Request);
        broker.Subscribe<PartyDoneLogicApplied>(Handle_Applied);
        broker.Subscribe<PlayerDisconnected>(Handle_Disconnected);
    }

    public void Dispose()
    {
        broker.Unsubscribe<RequestLandLordPrisonerDelivery>(Handle_Request);
        broker.Unsubscribe<PartyDoneLogicApplied>(Handle_Applied);
        broker.Unsubscribe<PlayerDisconnected>(Handle_Disconnected);
    }

    public void RequestDelivery(Quest quest, TroopRoster deliveredPrisoners)
    {
        if (ModInformation.IsServer) return;

        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objectManager.TryGetIdWithLogging(issue.IssueOwner, out var giverId))
        {
            Logger.Warning("Found no issue for {quest}, the prisoner delivery was not sent", quest.StringId);
            return;
        }

        // Shares the reliable ordered channel with the commit that follows, so the server reads this first
        network.SendAll(new RequestLandLordPrisonerDelivery(giverId, issue.StringId, rosters.PackTroopRosterData(deliveredPrisoners)));
    }

    private void Handle_Request(MessagePayload<RequestLandLordPrisonerDelivery> payload)
    {
        if (ModInformation.IsClient || !(payload.Who is NetPeer peer)) return;
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            pending.Remove(peer);

            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _)) return;
            if (!(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
            {
                Logger.Information("Refused the prisoner delivery of {issue} because the quest is no longer active", data.IssueId);
                return;
            }

            if (!ownerResolver.TryResolveRequestingOwner(issue, peer, out var controllerId, out var hero, out var party)) return;

            if (party.CurrentSettlement != quest.QuestGiver.CurrentSettlement)
            {
                Logger.Information("Refused the prisoner delivery of {issue} from {controller}: not at the landowner's village",
                    data.IssueId, controllerId);
                progress.Send(quest);
                return;
            }

            // Vanilla's IsTroopTransferable only lets the owner's bandit prisoners go
            var prisoners = new Dictionary<CharacterObject, (int Named, int Held)>();
            foreach (var element in rosters.UnpackTroopRosterData(data.Prisoners))
            {
                if (element.Character.Occupation != Occupation.Bandit || element.Number <= 0) continue;

                prisoners.TryGetValue(element.Character, out var named);
                prisoners[element.Character] = (named.Named + element.Number, party.PrisonRoster.GetTroopCount(element.Character));
            }

            pending[peer] = new PendingDelivery { Quest = quest, Owner = hero, Party = party, Prisoners = prisoners };
        }, context: nameof(LandLordPrisonerDeliveryHandler));
    }

    // Published on the game thread after the commit changed the rosters
    private void Handle_Applied(MessagePayload<PartyDoneLogicApplied> payload)
    {
        var data = payload.What;
        if (ModInformation.IsClient || data.Requester == null || !pending.TryGetValue(data.Requester, out var delivery)) return;
        pending.Remove(data.Requester);

        var quest = delivery.Quest;
        if (data.Mode != PartyScreenHelper.PartyScreenMode.PrisonerManage || !quest.IsOngoing ||
            delivery.Party.CurrentSettlement != quest.QuestGiver.CurrentSettlement)
        {
            Logger.Warning("Dropped the prisoner delivery of {quest}: the next commit was {mode}, quest ongoing {ongoing}",
                quest.StringId, data.Mode, quest.IsOngoing);
            return;
        }

        var delivered = 0;
        var reward = 0;
        using (new MainHeroSubstitutionScope(delivery.Owner, delivery.Party))
        {
            foreach (var prisoner in delivery.Prisoners)
            {
                var taken = prisoner.Value.Held - delivery.Party.PrisonRoster.GetTroopCount(prisoner.Key);
                var room = quest._maximumPrisonerCount - quest._deliveredPrisonerCount - delivered;
                var count = Math.Min(Math.Min(prisoner.Value.Named, taken), room);
                if (count <= 0) continue;

                delivered += count;
                var ransom = Campaign.Current.Models.RansomValueCalculationModel.PrisonerRansomValue(prisoner.Key, delivery.Owner);
                reward += (int)((float)(ransom * count) * PrisonerValueMultiplier);
            }
        }

        quest._deliveredPrisonerCount += delivered;
        quest._rewardGold += reward;
        if (quest._deliveredPrisonerCount >= quest._maximumPrisonerCount) quest._playerReachedMaximumAmount = true;

        progress.Send(quest);
    }

    private void Handle_Disconnected(MessagePayload<PlayerDisconnected> payload)
    {
        if (ModInformation.IsClient) return;
        GameThread.RunSafe(() => pending.Remove(payload.What.PlayerId), context: nameof(LandLordPrisonerDeliveryHandler));
    }
}
