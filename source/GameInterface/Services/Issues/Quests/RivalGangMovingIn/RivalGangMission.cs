using Common.Logging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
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

/// <summary>Runs the owner's dialogue mission over the server's battle and restores the town encounter.</summary>
internal interface IRivalGangMission
{
    void Open(Quest quest, NetworkRivalGangBattle data);
    void ReturnToTown(Quest quest);
    bool OwnsMission(Mission current);
    bool EndIfCancelled(Mission current);
    bool RecordResult(Mission current, MissionResult result);
    void AfterFight();
    void Cancel(Quest quest);
}

/// <inheritdoc/>
internal sealed class RivalGangMission : IRivalGangMission
{
    private sealed class Session
    {
        public readonly Quest Quest;
        public readonly MapEvent Battle;
        public readonly PlayerEncounter Town;
        public Mission Mission;
        public bool Cancelled;

        public Session(Quest quest, MapEvent battle, PlayerEncounter town)
        {
            Quest = quest;
            Battle = battle;
            Town = town;
        }
    }

    private static readonly ILogger Logger = LogManager.GetLogger<RivalGangMission>();
    private readonly IObjectManager objects;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IMapEventInitializationBarrier barrier;
    private Session session;

    public RivalGangMission(IObjectManager objects, IOutcomeDispatcher dispatcher, IMapEventInitializationBarrier barrier)
    {
        this.objects = objects;
        this.dispatcher = dispatcher;
        this.barrier = barrier;
    }

    public void Open(Quest quest, NetworkRivalGangBattle data)
    {
        if (session != null) return;
        try
        {
            if (TryOpen(quest, data)) return;
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not open the gang fight for {quest}", quest.StringId);
        }

        RestoreTown();
        dispatcher.BeforeQuestBranch(quest, (byte)Branch.AbortFight);
        ReturnToTown(quest);
    }

    public void ReturnToTown(Quest quest)
    {
        quest._isFinalStage = false;
        quest._isReadyToBeFinalized = false;
        GameMenu.ActivateGameMenu("town");
    }

    private bool TryOpen(Quest quest, NetworkRivalGangBattle data)
    {
        bool Failed(string reason)
        {
            Logger.Warning("Could not open gang fight for {quest}: {reason}", quest.StringId, reason);
            return false;
        }

        var party = Hero.MainHero?.PartyBelongedTo;
        if (party == null || party.CurrentSettlement != quest._questSettlement)
            return Failed("owner is outside the quest town");
        if (!objects.TryGetObjectWithLogging<MobileParty>(data.RivalPartyId, out var rival) ||
            !objects.TryGetObjectWithLogging<MobileParty>(data.AllyPartyId, out var ally) ||
            !objects.TryGetObjectWithLogging<Hero>(data.RivalHenchmanId, out var rivalHenchman) ||
            !objects.TryGetObjectWithLogging<Hero>(data.AllyHenchmanId, out var allyHenchman))
            return Failed("missing gang party or henchman");

        var battle = party.MapEvent;
        if (battle == null || battle.IsFinalized) return Failed("owner has no active battle");
        if (!barrier.IsCommitted(battle)) return Failed("battle has not committed");
        if (battle != rival.MapEvent || battle != ally.MapEvent) return Failed("gang parties are in a different battle");

        var owner = battle.AttackerSide.Parties.FirstOrDefault(p => p.Party == party.Party);
        if (owner?.Troops == null || !owner.Troops.Any(t => t.Troop == CharacterObject.PlayerCharacter && CanFight(t)))
            return Failed("owner cannot fight");

        quest._rivalGangLeaderParty = rival;
        quest._allyGangLeaderParty = ally;
        quest._rivalGangLeaderHenchmanHero = rivalHenchman;
        quest._allyGangLeaderHenchmanHero = allyHenchman;
        session = new Session(quest, battle, PlayerEncounter.Current);
        // RestartPlayerEncounter would close the settlement, and StartBattle would request a second battle.
        using (new AllowedThread())
        {
            PlayerEncounter.Start();
            PlayerEncounter.Current.SetupFields(party.Party, rival.Party);
            PlayerEncounter.Current._mapEvent = battle;
        }

        GameMenu.ActivateGameMenu("rival_gang_quest_after_fight");
        quest._isReadyToBeFinalized = true;
        // Keep the exact mission from OpenNew. Mission.Current is still null until the first loading tick.
        var settlement = quest._questSettlement;
        var level = settlement.Town.GetWallLevel();
        session.Mission = (Mission)CampaignMission.OpenCombatMissionWithDialogue(
            settlement.LocationComplex.GetScene("center", level), rivalHenchman.CharacterObject, level);
        if (session.Mission == null) return Failed("the dialogue mission did not open");

        // OpenNew constructs both suppliers synchronously. Keep the original descriptors for casualty reports.
        SelectFighters(battle.AttackerSide._readyTroopsPriorityList, owner, CharacterObject.PlayerCharacter);
        return true;
    }

    internal static void SelectFighters(
        List<(FlattenedTroopRosterElement Troop, MapEventParty Party, float Priority)> ready,
        MapEventParty owner, CharacterObject player)
    {
        // The controller takes 25 once per side. Put the owner and five best healthy troops before the allies.
        var fighters = owner.Troops.Where(CanFight)
            .OrderByDescending(t => t.Troop == player)
            .ThenByDescending(t => t.Troop.Level)
            .Take(Quest.MaxNumberOfPlayerOwnedTroops + 1)
            .Select(t => (Troop: t, Party: owner, Priority: 1f));
        ready.RemoveAll(t => t.Party == owner);
        ready.InsertRange(0, fighters);
    }

    private static bool CanFight(FlattenedTroopRosterElement troop) => !troop.IsWounded && !troop.IsKilled && !troop.IsRouted;

    public bool OwnsMission(Mission current) => current != null && session?.Mission == current;

    public bool EndIfCancelled(Mission current)
    {
        if (!OwnsMission(current) || !session.Cancelled) return false;
        if (current.CurrentState == Mission.State.Continuing) current.EndMission();
        return true;
    }

    public bool RecordResult(Mission current, MissionResult result)
    {
        if (!OwnsMission(current)) return false;
        if (session.Cancelled || !session.Quest.IsOngoing) return true;
        // StartFight changes mission teams only. Keep victory relative to the player's original map side.
        if (result?.PlayerVictory == true) session.Battle._battleState = BattleState.AttackerVictory;
        else if (result?.PlayerDefeated == true) session.Battle._battleState = BattleState.DefenderVictory;
        return true;
    }

    public void AfterFight()
    {
        // The menu also initializes before the mission opens.
        if (session?.Mission == null) return;
        var fight = session;
        RestoreTown();
        if (fight.Cancelled || !fight.Quest.IsOngoing)
        {
            GameMenu.ActivateGameMenu("town");
            return;
        }

        var branch = RivalGangMovingInFinalizationProofStrategy.BranchFor(
            fight.Battle.BattleState, fight.Quest._hasBetrayedQuestGiver);
        dispatcher.BeforeQuestBranch(fight.Quest, (byte)branch);
        if (branch != Branch.LoyalVictory) GameMenu.SwitchToMenu("town");
    }

    private void RestoreTown()
    {
        if (session == null) return;
        Campaign.Current.PlayerEncounter = session.Town;
        session = null;
    }

    public void Cancel(Quest quest)
    {
        if (session?.Quest == quest)
        {
            session.Cancelled = true;
            EndIfCancelled(session.Mission);
            return;
        }

        // Cancellation can arrive while the owner is waiting for the start or hand-in response.
        var menu = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
        if (menu == "rival_gang_quest_before_fight" || menu == "rival_gang_quest_after_fight" ||
            menu == "rival_gang_quest_wait_duration_is_over") GameMenu.ActivateGameMenu("town");
    }
}
