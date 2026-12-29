using Common;
using Common.Logging;
using Common.Util;
using Coop.Api;
using Coop.Api.Messaging;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Branch = GameInterface.Services.Issues.Quests.RivalGangMovingIn.RivalGangMovingInBranch;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Opens the solo dialogue mission over the server's map event and keeps the town encounter for the return.</summary>
internal sealed class RivalGangEncounterHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<RivalGangEncounterHandler>();
    private readonly IMessageBroker broker;
    private readonly IControllerIdProvider controller;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnerResolver owners;
    private readonly IIssueConversationGuard conversations;
    private readonly IObjectManager objects;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IRivalGangBattleService battles;
    private readonly IMapEventInitializationBarrier barrier;
    private PlayerEncounter town;
    private Quest fighting;
    private MapEvent battle;

    public RivalGangEncounterHandler(IMessageBroker broker, IIssueResolver issues, IIssueOwnerResolver owners,
        IIssueConversationGuard conversations, IObjectManager objects, IOutcomeDispatcher dispatcher,
        IRivalGangBattleService battles, IMapEventInitializationBarrier barrier, IQuestFeatureFlag feature,
        IControllerIdProvider controller)
    {
        this.broker = broker;
        this.controller = controller;
        this.issues = issues;
        this.owners = owners;
        this.conversations = conversations;
        this.objects = objects;
        this.dispatcher = dispatcher;
        this.battles = battles;
        this.barrier = barrier;
        if (!feature.IsEnabled) return;
        broker.Subscribe<NetworkRivalGangBattle>(Receive);
        broker.Subscribe<PlayerLeft>(Disconnected);
        broker.Subscribe<NetworkIssueOwnershipSnapshot>(Rejoined);
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkRivalGangBattle>(Receive);
        broker.Unsubscribe<PlayerLeft>(Disconnected);
        broker.Unsubscribe<NetworkIssueOwnershipSnapshot>(Rejoined);
    }

    private void Rejoined(MessagePayload<NetworkIssueOwnershipSnapshot> payload)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            // The save carries the server's unstarted quest. Read the snapshot directly because the
            // framework's subscriber can still be waiting to replace its ownership registry.
            foreach (var entry in payload.What.Owners ?? Array.Empty<IssueOwnershipData>())
            {
                if (entry.ControllerId != controller.ControllerId ||
                    !issues.TryResolve(entry.IssueOwnerId, entry.IssueId, out _, out var issue, out _) ||
                    !(issue.IssueQuest is Quest quest) || !quest.IsOngoing ||
                    Campaign.Current.QuestManager.Quests.Contains(quest)) continue;

                using (new AllowedThread())
                {
                    quest.InitializeQuestOnLoadWithQuestManager();
                    Campaign.Current.QuestManager.OnQuestStarted(quest);
                    quest.AddTrackedObject(quest.QuestGiver);
                }
            }
        }, context: nameof(Rejoined));
    }

    private void Disconnected(MessagePayload<PlayerLeft> payload)
    {
        // Published on the game thread before the server parks the party.
        if (!objects.TryGetObjectWithLogging<Hero>(payload.What.HeroId, out var owner)) return;
        dispatcher.RunAsOwner<Quest>(owner, quest =>
        {
            if (quest._isReadyToBeFinalized) battles.Interrupt(quest);
        });
    }

    private void Receive(MessagePayload<NetworkRivalGangBattle> payload)
    {
        if (ModInformation.IsServer) return;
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
                quest._isFinalStage = false;
                quest._isReadyToBeFinalized = false;
                GameMenu.ActivateGameMenu("town");
                break;
            case RivalGangNotice.Fight:
                if (fighting != null) return;
                try
                {
                    if (TryOpen(quest, data)) return;
                }
                catch (Exception e)
                {
                    Logger.Error(e, "Could not open the gang fight for {quest}", quest.StringId);
                    RestoreTown();
                }
                dispatcher.BeforeQuestBranch(quest, (byte)Branch.AbortFight);
                quest._isFinalStage = false;
                quest._isReadyToBeFinalized = false;
                GameMenu.ActivateGameMenu("town");
                break;
            case RivalGangNotice.HandIn:
                if (!objects.TryGetObjectWithLogging<Hero>(data.AllyHenchmanId, out var henchman))
                {
                    // Reopen the earned conversation from the giver after reconnecting.
                    GameMenu.ActivateGameMenu("town");
                    return;
                }
                quest._allyGangLeaderHenchmanHero = henchman;
                // A town hosted by another player cannot spawn this quest's private visitor.
                quest.AddQuestGiverGangLeaderOnSuccessDialogFlow();
                CampaignMapConversation.OpenConversation(
                    new ConversationCharacterData(CharacterObject.PlayerCharacter, null, noHorse: true, noWeapon: true),
                    new ConversationCharacterData(henchman.CharacterObject, null, noHorse: true, noWeapon: true));
                break;
        }
    }

    private bool TryOpen(Quest quest, NetworkRivalGangBattle data)
    {
        var party = Hero.MainHero?.PartyBelongedTo;
        if (party == null || party.CurrentSettlement != quest._questSettlement ||
            !objects.TryGetObjectWithLogging<MobileParty>(data.RivalPartyId, out var rival) ||
            !objects.TryGetObjectWithLogging<MobileParty>(data.AllyPartyId, out var ally) ||
            !objects.TryGetObjectWithLogging<Hero>(data.RivalHenchmanId, out var rivalHenchman) ||
            !objects.TryGetObjectWithLogging<Hero>(data.AllyHenchmanId, out var allyHenchman)) return false;

        var mapEvent = party.MapEvent;
        if (mapEvent == null || mapEvent.IsFinalized || !barrier.IsCommitted(mapEvent) ||
            mapEvent != rival.MapEvent || mapEvent != ally.MapEvent) return false;

        quest._rivalGangLeaderParty = rival;
        quest._allyGangLeaderParty = ally;
        quest._rivalGangLeaderHenchmanHero = rivalHenchman;
        quest._allyGangLeaderHenchmanHero = allyHenchman;
        battle = mapEvent;
        fighting = quest;
        town = PlayerEncounter.Current;
        // RestartPlayerEncounter would close the settlement, and StartBattle would request a second battle.
        using (new AllowedThread())
        {
            PlayerEncounter.Start();
            PlayerEncounter.Current.SetupFields(party.Party, rival.Party);
            PlayerEncounter.Current._mapEvent = battle;
        }

        quest._isReadyToBeFinalized = false;
        GameMenu.ActivateGameMenu("rival_gang_quest_after_fight");
        quest._isReadyToBeFinalized = true;
        PlayerEncounter.StartCombatMissionWithDialogueInTownCenter(rivalHenchman.CharacterObject);
        return true;
    }

    public bool RecordResult(bool won)
    {
        if (fighting == null || PlayerEncounter.Battle != battle) return false;
        if (!fighting.IsOngoing) return true;
        // StartFight changes mission teams only. Vanilla measures victory relative to the player's original map side.
        battle._battleState = won ? BattleState.AttackerVictory : BattleState.DefenderVictory;
        return true;
    }

    public void AfterFight()
    {
        if (fighting == null || !fighting._isReadyToBeFinalized) return;
        var quest = fighting;
        var won = quest.IsOngoing && battle.WinningSide == BattleSideEnum.Attacker;
        RestoreTown();
        if (!quest.IsOngoing)
        {
            GameMenu.ActivateGameMenu("town");
            return;
        }

        if (quest._hasBetrayedQuestGiver)
        {
            if (won) quest.OnBattleWonWithBetrayal();
            else quest.OnBattleLostWithBetrayal();
        }
        else if (won) dispatcher.BeforeQuestBranch(quest, (byte)Branch.LoyalVictory);
        else quest.OnQuestFailedWithDefeat();
    }

    private void RestoreTown()
    {
        if (fighting == null) return;
        Campaign.Current.PlayerEncounter = town;
        town = null;
        fighting = null;
    }

    public bool KeepsTown(MapEvent destroyed)
    {
        if (destroyed == null || destroyed != battle) return false;
        if (fighting == null) battle = null;
        return true;
    }

    public void Cancel(Quest quest)
    {
        if (fighting == quest)
        {
            Mission.Current?.EndMission();
            return;
        }

        // Cancellation can arrive while the owner is waiting for the start or hand-in response.
        var menu = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
        if (menu == "rival_gang_quest_before_fight" || menu == "rival_gang_quest_after_fight" ||
            menu == "rival_gang_quest_wait_duration_is_over") GameMenu.ActivateGameMenu("town");
    }
}
