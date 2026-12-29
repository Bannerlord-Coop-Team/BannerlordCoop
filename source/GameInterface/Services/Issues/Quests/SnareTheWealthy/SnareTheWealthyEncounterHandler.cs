using Common;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using Helpers;
using LiteNetLib;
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
    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnerResolver owners;
    private readonly IIssueConversationGuard conversations;
    private readonly IQuestSolutionAcceptCoordinator accepts;
    private readonly IOwnerQuestJournalReplayer journals;
    private readonly SnareTheWealthyWorldEventHandler events;

    public SnareTheWealthyEncounterHandler(IMessageBroker broker, INetwork network, IObjectManager objects,
        IIssueResolver issues, IIssueOwnerResolver owners, IIssueConversationGuard conversations,
        IQuestSolutionAcceptCoordinator accepts, IOwnerQuestJournalReplayer journals,
        SnareTheWealthyWorldEventHandler events, IQuestFeatureFlag feature)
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

    public bool Request(Quest quest, SnareTheWealthyAction action)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (!quest.IsOngoing || issue == null || !owners.IsLocalOwner(issue) ||
            !objects.TryGetIdWithLogging(quest.QuestGiver, out var giverId)) return false;

        network.SendAll(new RequestSnareTheWealthyAction(giverId, issue.StringId, action));
        return true;
    }

    public void StartBattle(Quest quest, Choice choice)
    {
        var owner = Hero.MainHero.PartyBelongedTo;
        if (owner == null || owner.MapEvent != null || quest._playerChoice != Choice.None ||
            quest._gangParty?.IsActive != true || quest._caravanParty?.IsActive != true ||
            quest._gangParty.MapEvent != null || quest._caravanParty.MapEvent != null) return;

        var action = choice switch
        {
            Choice.SidedWithGang => SnareTheWealthyAction.SideWithGang,
            Choice.SidedWithCaravan => SnareTheWealthyAction.SideWithCaravan,
            _ => SnareTheWealthyAction.BetrayBoth,
        };
        // Both requests use the reliable ordered channel. The server consumes this choice during creation.
        if (!Request(quest, action)) return;
        var attacker = choice == Choice.SidedWithGang ? quest._caravanParty : quest._gangParty;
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
                !(issue.IssueQuest is Quest quest) || !quest.IsOngoing ||
                !owners.TryResolveRequestingOwner(issue, peer, out _, out var hero, out var party) ||
                hero.PartyBelongedTo != party || party.MapEvent != null) return;

            using (new MainHeroSubstitutionScope(hero, party))
            {
                if (request.Action == SnareTheWealthyAction.HireEscort)
                {
                    Spawn(quest, party, peer, request);
                    return;
                }

                var gang = quest._gangParty;
                if (gang?.IsActive != true || quest._caravanParty?.IsActive != true ||
                    gang.MapEvent != null || quest._caravanParty.MapEvent != null) return;

                if (request.Action == SnareTheWealthyAction.VisitAlone || request.Action == SnareTheWealthyAction.MeetGang)
                {
                    if (party.CurrentSettlement != quest._targetSettlement) return;
                    quest._canEncounterConversationStart = request.Action == SnareTheWealthyAction.MeetGang;
                    if (quest._canEncounterConversationStart && gang.CurrentSettlement != null)
                        LeaveSettlementAction.ApplyForParty(gang);
                    // PlayerEncounter.Finish alone cannot leave a settlement on a client.
                    LeaveSettlementAction.ApplyForParty(party);
                    return;
                }

                if (!quest._canEncounterConversationStart || quest._playerChoice != Choice.None) return;
                events.PrepareBattle(quest, hero, party, request.Action);
            }
        }, context: nameof(SnareTheWealthyEncounterHandler));
    }

    private void Spawn(Quest quest, MobileParty party, NetPeer peer, RequestSnareTheWealthyAction request)
    {
        if (quest._caravanParty == null)
        {
            var town = quest._targetMerchantCharacter.HeroObject.CurrentSettlement;
            if (town == null || party.CurrentSettlement != town || FindBanditClan(party) == null) return;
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
            !objects.TryGetIdWithLogging(quest._gangParty, out var gangId)) return;

        network.Send(peer, new NetworkSnareTheWealthyParties(request.IssueOwnerId, request.IssueId, caravanId,
            gangId, quest.JournalEntries.Select(log => new IssueJournalEntry(log)).ToArray()));
    }

    internal static Clan FindBanditClan(MobileParty owner)
    {
        var hideout = SettlementHelper.FindNearestHideoutToMobileParty(owner, MobileParty.NavigationType.Default,
            settlement => settlement.IsActive);
        return hideout == null ? null : Clan.BanditFactions.FirstOrDefault(clan => clan.Culture == hideout.Settlement.Culture);
    }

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
