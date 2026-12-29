using Common;
using Common.Logging;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Runs the owner's dialogue consequences on the server and leaves the conversation mission local.</summary>
internal class SnareTheWealthyEncounterHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<SnareTheWealthyEncounterHandler>();
    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnerResolver owners;
    private readonly IIssueConversationGuard conversations;
    private readonly IQuestSolutionAcceptCoordinator accepts;
    private readonly IOwnerQuestJournalReplayer journals;
    private readonly ISnareTheWealthyWorldEventService events;
    private readonly ISnareTheWealthyBattleService battles;

    public SnareTheWealthyEncounterHandler(IMessageBroker broker, INetwork network, IObjectManager objects,
        IIssueResolver issues, IIssueOwnerResolver owners, IIssueConversationGuard conversations,
        IQuestSolutionAcceptCoordinator accepts, IOwnerQuestJournalReplayer journals,
        ISnareTheWealthyWorldEventService events, ISnareTheWealthyBattleService battles, IQuestFeatureFlag feature)
    {
        this.broker = broker;
        this.network = network;
        this.objects = objects;
        this.issues = issues;
        this.owners = owners;
        this.conversations = conversations;
        this.accepts = accepts;
        this.journals = journals;
        this.events = events;
        this.battles = battles;
        if (!feature.IsEnabled) return;
        broker.Subscribe<RequestSnareTheWealthyAction>(Requested);
        broker.Subscribe<NetworkSnareTheWealthyParties>(Created);
    }

    public void Dispose()
    {
        broker.Unsubscribe<RequestSnareTheWealthyAction>(Requested);
        broker.Unsubscribe<NetworkSnareTheWealthyParties>(Created);
    }

    public void HireEscort(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue != null)
            accepts.RunWhenAccepted(issue, () => Request(quest, SnareTheWealthyAction.HireEscort));
    }

    private bool Request(Quest quest, SnareTheWealthyAction action)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (!quest.IsOngoing || issue == null || !owners.IsLocalOwner(issue) ||
            !objects.TryGetIdWithLogging(quest.QuestGiver, out var giverId)) return false;

        network.SendAll(new RequestSnareTheWealthyAction(giverId, issue.StringId, action));
        return true;
    }

    public bool BeginConversation(Quest quest, SnareTheWealthyAction action)
    {
        var owner = MobileParty.MainParty;
        if (owner == null || owner.CurrentSettlement != quest._targetSettlement) return false;
        if (!SnareTheWealthyBattleSetup.ArePartiesFree(quest)) return false;

        quest._canEncounterConversationStart = false;
        if (!Request(quest, action)) return false;

        // Otherwise the party enters the village again and reopens the conversation every tick.
        owner.SetMoveModeHold();
        // MobilePartyMovementStatePatches skips this during approved entry, leaving the followed party set.
        owner.SetNavigationModeHold();
        broker.Publish(quest, new PartyBehaviorChangeAttempted(owner));
        return true;
    }

    public void StartBattle(Quest quest, Choice choice)
    {
        var owner = Hero.MainHero.PartyBelongedTo;
        if (owner == null || owner.MapEvent != null) return;
        if (quest._playerChoice != Choice.None) return;
        if (!SnareTheWealthyBattleSetup.ArePartiesFree(quest)) return;

        // Both requests use the reliable ordered channel. The server consumes this choice during creation.
        if (!Request(quest, choice.ToAction())) return;
        var attacker = SnareTheWealthyBattleSetup.AttackerFor(quest, choice);
        PlayerEncounter.Start();
        PlayerEncounter.Current.SetupFields(attacker.Party, owner.Party);
        quest._playerChoice = choice;
        try
        {
            PlayerEncounter.StartBattle();
        }
        finally
        {
            if (owner.MapEvent == null)
            {
                quest._playerChoice = Choice.None;
                quest._canEncounterConversationStart = false;
            }
        }
    }

    private void Requested(MessagePayload<RequestSnareTheWealthyAction> payload)
    {
        if (ModInformation.IsClient || !(payload.Who is NetPeer peer)) return;
        var request = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!issues.TryResolve(request.IssueOwnerId, request.IssueId, out _, out var issue, out _) ||
                !(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
            {
                Refused(request, "quest is no longer active");
                return;
            }
            if (!owners.TryResolveRequestingOwner(issue, peer, out _, out var hero, out var party) ||
                hero.PartyBelongedTo != party || party.MapEvent != null)
            {
                Refused(request, "owner is unavailable, away from their party or in battle");
                return;
            }

            using (new MainHeroSubstitutionScope(hero, party))
            {
                if (request.Action != SnareTheWealthyAction.HireEscort && !SnareTheWealthyBattleSetup.ArePartiesFree(quest))
                {
                    Refused(request, "caravan or gang is missing or in battle");
                    return;
                }

                switch (request.Action)
                {
                    case SnareTheWealthyAction.HireEscort:
                        Spawn(quest, party, peer, request);
                        break;
                    case SnareTheWealthyAction.VisitAlone:
                    case SnareTheWealthyAction.MeetGang:
                        if (party.CurrentSettlement != quest._targetSettlement)
                            Refused(request, "owner is outside the ambush village");
                        else
                            LeaveForConversation(quest, party, request.Action == SnareTheWealthyAction.MeetGang);
                        break;
                    default:
                        if (!quest._canEncounterConversationStart || quest._playerChoice != Choice.None)
                            Refused(request, "ambush conversation has not started or a side was already chosen");
                        else
                            battles.PrepareBattle(peer, quest, hero, party, request.Action.ToChoice());
                        break;
                }
            }
        }, context: nameof(SnareTheWealthyEncounterHandler));
    }

    private static void LeaveForConversation(Quest quest, MobileParty party, bool meetGang)
    {
        quest._canEncounterConversationStart = meetGang;
        if (meetGang && quest._gangParty.CurrentSettlement != null)
            LeaveSettlementAction.ApplyForParty(quest._gangParty);
        // PlayerEncounter.Finish alone cannot leave a settlement on a client.
        LeaveSettlementAction.ApplyForParty(party);
    }

    private void Spawn(Quest quest, MobileParty party, NetPeer peer, RequestSnareTheWealthyAction request)
    {
        if (quest._caravanParty == null)
        {
            var town = quest._targetMerchantCharacter.HeroObject.CurrentSettlement;
            if (town == null || party.CurrentSettlement != town)
            {
                Refused(request, "owner is outside the merchant's town");
                return;
            }
            if (SnareTheWealthyBattleSetup.FindBanditClan(party) == null)
            {
                Refused(request, "no nearby bandit clan");
                return;
            }
            try
            {
                quest.SpawnQuestParties();
                events.TrackParties(quest);
            }
            catch
            {
                events.End(quest);
                throw;
            }
        }

        if (!objects.TryGetIdWithLogging(quest._caravanParty, out var caravanId) ||
            !objects.TryGetIdWithLogging(quest._gangParty, out var gangId))
        {
            Refused(request, "caravan or gang has no network id");
            return;
        }

        network.Send(peer, new NetworkSnareTheWealthyParties(request.IssueOwnerId, request.IssueId, caravanId,
            gangId, quest.JournalEntries.Select(log => new IssueJournalEntry(log)).ToArray()));
    }

    private static void Refused(RequestSnareTheWealthyAction request, string reason) =>
        Logger.Information("Refused Snare the Wealthy {Action} for {IssueId} because {Reason}",
            request.Action, request.IssueId, reason);

    private void Created(MessagePayload<NetworkSnareTheWealthyParties> payload)
    {
        if (ModInformation.IsServer) return;
        var data = payload.What;
        GameThread.RunSafe(() => conversations.RunInOrder(() =>
        {
            if (!issues.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
                !(issue.IssueQuest is Quest quest) || !quest.IsOngoing || !owners.IsLocalOwner(issue) ||
                !objects.TryGetObjectWithLogging<MobileParty>(data.CaravanId, out var caravan) ||
                !objects.TryGetObjectWithLogging<MobileParty>(data.GangId, out var gang)) return;

            quest._caravanParty = caravan;
            quest._gangParty = gang;
            if (!quest.IsTracked(caravan)) quest.AddTrackedObject(caravan);
            if (!quest.IsTracked(quest._targetSettlement)) quest.AddTrackedObject(quest._targetSettlement);
            journals.Merge(quest, data.IssueId, data.Journal);
        }, data.IssueOwnerId), context: nameof(SnareTheWealthyEncounterHandler));
    }
}
