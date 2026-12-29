using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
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
    private readonly INetwork network;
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
    private Mission mission;
    private bool cancelled;

    public RivalGangEncounterHandler(IMessageBroker broker, IIssueResolver issues, IIssueOwnerResolver owners,
        IIssueConversationGuard conversations, IObjectManager objects, IOutcomeDispatcher dispatcher,
        IRivalGangBattleService battles, IMapEventInitializationBarrier barrier, IQuestFeatureFlag feature,
        INetwork network)
    {
        this.broker = broker;
        this.network = network;
        this.issues = issues;
        this.owners = owners;
        this.conversations = conversations;
        this.objects = objects;
        this.dispatcher = dispatcher;
        this.battles = battles;
        this.barrier = barrier;
        if (!feature.IsEnabled) return;
        broker.Subscribe<NetworkRivalGangBattle>(Receive);
        broker.Subscribe<RequestRivalGangRout>(Routed);
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkRivalGangBattle>(Receive);
        broker.Unsubscribe<RequestRivalGangRout>(Routed);
    }

    public void ReportRout(MapEventParty party, UniqueTroopDescriptor troop)
    {
        if (fighting == null || cancelled || party.Party.MapEvent != battle ||
            !objects.TryGetIdWithLogging(party, out var id)) return;

        party.Troops.OnTroopRouted(troop);
        network.SendAll(new RequestRivalGangRout(id, troop.UniqueSeed));
    }

    private void Routed(MessagePayload<RequestRivalGangRout> payload)
    {
        if (ModInformation.IsClient || !(payload.Who is NetPeer peer)) return;
        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (objects.TryGetObjectWithLogging<MapEventParty>(data.MapEventPartyId, out var party))
                battles.Route(peer, party, new UniqueTroopDescriptor(data.TroopSeed));
        }, context: nameof(Routed));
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

        var owner = mapEvent.AttackerSide.Parties.FirstOrDefault(p => p.Party == party.Party);
        if (owner?.Troops == null || !owner.Troops.Any(t => t.Troop == CharacterObject.PlayerCharacter && CanFight(t)))
            return false;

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
        // Keep the exact mission from OpenNew. Mission.Current is still null until the first loading tick.
        var settlement = quest._questSettlement;
        var level = settlement.Town.GetWallLevel();
        mission = (Mission)CampaignMission.OpenCombatMissionWithDialogue(settlement.LocationComplex.GetScene("center", level),
            rivalHenchman.CharacterObject, level);
        if (mission == null)
        {
            RestoreTown();
            return false;
        }
        // OpenNew constructs both suppliers synchronously. Keep the original descriptors for casualty reports.
        SelectFighters(battle.AttackerSide._readyTroopsPriorityList, owner, CharacterObject.PlayerCharacter);
        return true;
    }

    internal static void SelectFighters(List<(FlattenedTroopRosterElement, MapEventParty, float)> ready,
        MapEventParty owner, CharacterObject player)
    {
        // The controller takes 25 once per side. Put the owner and five best healthy troops before the allies.
        var fighters = owner.Troops.Where(CanFight)
            .OrderByDescending(t => t.Troop == player)
            .ThenByDescending(t => t.Troop.Level)
            .Take(6)
            .Select(t => (t, owner, 1f));
        ready.RemoveAll(t => t.Item2 == owner);
        ready.InsertRange(0, fighters);
    }

    private static bool CanFight(FlattenedTroopRosterElement troop) => !troop.IsWounded && !troop.IsKilled && !troop.IsRouted;

    public bool OwnsMission(Mission current) => mission != null && mission == current;

    public bool EndIfCancelled(Mission current)
    {
        if (!cancelled || !OwnsMission(current)) return false;
        if (current.CurrentState == Mission.State.Continuing) current.EndMission();
        return true;
    }

    public bool RecordResult(Mission current, MissionResult result)
    {
        if (!OwnsMission(current)) return false;
        if (cancelled || !fighting.IsOngoing) return true;
        // StartFight changes mission teams only. Keep victory relative to the player's original map side.
        if (result?.PlayerVictory == true) battle._battleState = BattleState.AttackerVictory;
        else if (result?.PlayerDefeated == true) battle._battleState = BattleState.DefenderVictory;
        return true;
    }

    public void AfterFight()
    {
        if (fighting == null || !fighting._isReadyToBeFinalized) return;
        var quest = fighting;
        var interrupted = cancelled || !quest.IsOngoing;
        var result = battle.BattleState;
        RestoreTown();
        if (interrupted)
        {
            GameMenu.ActivateGameMenu("town");
            return;
        }

        // An ordered retreat ends the mission without a result. The quest fails, but the party hasn't lost a field battle.
        if (result == BattleState.None)
        {
            var branch = quest._hasBetrayedQuestGiver ? Branch.BetrayalRetreat : Branch.LoyalRetreat;
            dispatcher.BeforeQuestBranch(quest, (byte)branch);
            GameMenu.SwitchToMenu("town");
            return;
        }

        var won = result == BattleState.AttackerVictory;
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
        mission = null;
        cancelled = false;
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
            cancelled = true;
            EndIfCancelled(mission);
            return;
        }

        // Cancellation can arrive while the owner is waiting for the start or hand-in response.
        var menu = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
        if (menu == "rival_gang_quest_before_fight" || menu == "rival_gang_quest_after_fight" ||
            menu == "rival_gang_quest_wait_duration_is_over") GameMenu.ActivateGameMenu("town");
    }
}
