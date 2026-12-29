using Common;
using Common.Logging;
using Common.Network;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEventSides;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Owns the temporary gangs until the quest ends or the owner disconnects.</summary>
internal interface IRivalGangBattleService
{
    void Start(Quest quest);
    bool Finish(Quest quest, BattleState result, bool betrayed);
    bool AwaitingHandIn(Quest quest);
    void Abort(Quest quest);
    void Release(Quest quest);
}

/// <inheritdoc/>
internal sealed class RivalGangBattleService : IRivalGangBattleService
{
    private static readonly ILogger Logger = LogManager.GetLogger<RivalGangBattleService>();
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly IPlayerManager players;
    private readonly INetwork network;
    private readonly IQuestPartyCleanup cleanup;
    private readonly IScriptedPartyJoinScope joins;
    private readonly IScriptedBattleTracker scriptedBattles;
    private readonly Dictionary<Quest, (Hero Owner, MobileParty Party)> fights = new();
    private readonly HashSet<Quest> handIns = new();

    public RivalGangBattleService(IObjectManager objects, IIssueOwnerResolver owners, IPlayerManager players,
        INetwork network, IQuestPartyCleanup cleanup, IScriptedPartyJoinScope joins, IScriptedBattleTracker scriptedBattles)
    {
        this.objects = objects;
        this.owners = owners;
        this.players = players;
        this.network = network;
        this.cleanup = cleanup;
        this.joins = joins;
        this.scriptedBattles = scriptedBattles;
    }

    public void Start(Quest quest)
    {
        if (fights.ContainsKey(quest) || AwaitingHandIn(quest)) return;
        var owner = Hero.MainHero;
        var party = owner?.PartyBelongedTo;
        var town = quest._questSettlement;
        var atTown = party != null && town != null && party.CurrentSettlement == town;
        var ready = quest._preparationCompletionTime.IsPast && CampaignTime.Now.IsNightTime && !quest.QuestDueTime.IsPast;
        if (!atTown || !ready || town.SiegeEvent != null || owner.IsWounded ||
            party.MapEvent != null || party.AttachedTo != null || party.AttachedParties.Count > 0)
        {
            Send(quest, RivalGangNotice.Refused);
            return;
        }

        try
        {
            quest.CreateRivalGangLeaderParty();
            quest.CreateAllyGangLeaderParty();
            // Initialize announces the player to nearby reinforcements before OnMapEventCreated.
            var battle = new MapEvent();
            TrackFight(quest, owner, party, battle);
            quest._preparationsComplete = true;
            quest._isFinalStage = true;
            quest._isReadyToBeFinalized = true;
            battle.Initialize(party.Party, quest._rivalGangLeaderParty.Party, new FieldBattleEventComponent(battle));
            Campaign.Current.MapEventManager.OnMapEventCreated(battle);
            var ally = quest._allyGangLeaderParty.Party;
            using (joins.Enter(ally))
                ally.MapEventSide = battle.AttackerSide;

            var allyJoined = ally.MapEventSide == battle.AttackerSide && battle.AttackerSide.Parties.Any(p => p.Party == ally);
            if (!allyJoined) Logger.Error("Ally did not join the gang fight for {quest}", quest.StringId);
            else if (Send(quest, RivalGangNotice.Fight)) return;
            else Logger.Warning("Could not send the gang fight notice for {quest}", quest.StringId);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not start the gang fight for {quest}", quest.StringId);
        }

        Abort(quest);
        Send(quest, RivalGangNotice.Refused);
    }

    internal void TrackFight(Quest quest, Hero owner, MobileParty party, MapEvent battle)
    {
        if (battle != null) scriptedBattles.Mark(battle);
        cleanup.Track(quest._rivalGangLeaderParty, quest._rivalGangLeaderHenchmanHero);
        cleanup.Track(quest._allyGangLeaderParty, quest._allyGangLeaderHenchmanHero);
        fights.Add(quest, (owner, party));
    }

    private bool Send(Quest quest, RivalGangNotice notice)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetIdWithLogging(issue.IssueOwner, out var giverId) ||
            !owners.TryGetOwnerControllerId(issue, out var controllerId) ||
            !players.TryGetPeer(controllerId, out var peer)) return false;

        string rival = null, ally = null, rivalHenchman = null, allyHenchman = null;
        if (notice == RivalGangNotice.Fight &&
            (!objects.TryGetIdWithLogging(quest._rivalGangLeaderParty, out rival) ||
             !objects.TryGetIdWithLogging(quest._allyGangLeaderParty, out ally) ||
             !objects.TryGetIdWithLogging(quest._rivalGangLeaderHenchmanHero, out rivalHenchman) ||
             !objects.TryGetIdWithLogging(quest._allyGangLeaderHenchmanHero, out allyHenchman))) return false;

        network.Send(peer, new NetworkRivalGangBattle(giverId, issue.StringId, notice,
            rival, ally, rivalHenchman, allyHenchman));
        return true;
    }

    public bool Finish(Quest quest, BattleState result, bool betrayed)
    {
        if (!fights.TryGetValue(quest, out var fight)) return false;
        var battle = fight.Party.MapEvent;
        var gangsInBattle = battle != null && !battle.IsFinalized && battle == quest._rivalGangLeaderParty?.MapEvent &&
            battle == quest._allyGangLeaderParty?.MapEvent;
        if (!gangsInBattle || fight.Owner.PartyBelongedTo != fight.Party)
        {
            Abort(quest);
            Send(quest, RivalGangNotice.Refused);
            return false;
        }

        quest._hasBetrayedQuestGiver = betrayed;
        EndBattle(quest, result);
        if (result == BattleState.AttackerVictory && !betrayed)
        {
            handIns.Add(quest);
            Send(quest, RivalGangNotice.HandIn);
        }
        else RemoveParties(quest);
        return true;
    }

    public bool AwaitingHandIn(Quest quest) => handIns.Contains(quest);

    public void Release(Quest quest)
    {
        handIns.Remove(quest);
        EndBattle(quest, BattleState.None);
        RemoveParties(quest);
    }

    private void EndBattle(Quest quest, BattleState result)
    {
        if (!fights.TryGetValue(quest, out var fight)) return;
        fights.Remove(quest);
        var battle = fight.Party.MapEvent;
        if (battle == null || battle.IsFinalized || battle != quest._rivalGangLeaderParty?.MapEvent) return;
        FinalizeBattle(fight.Owner, fight.Party, battle, result);
    }

    private static void FinalizeBattle(Hero hero, MobileParty party, MapEvent battle, BattleState result)
    {
        using var scope = new MainHeroSubstitutionScope(hero, party);
        // Score hits arrive before the result. Commit just the owner's hit XP. The BattleState setter
        // would also run field battle rewards, loot and captivity for the whole campaign party.
        var owner = battle.AttackerSide.Parties.FirstOrDefault(p => p.Party == party.Party);
        if (owner?.Troops != null)
            GameThread.RunSafe(() => owner.CommitXpGain(), context: nameof(FinalizeBattle));

        // The solo mission reports kills and wounds to MapEventParty. Incidents read the side totals at MapEventEnded.
        foreach (var side in battle.Sides)
            side.TroopCasualties += side.Parties.Sum(p => p.DiedInBattle.TotalManCount + p.WoundedInBattle.TotalManCount);

        battle._battleState = result;
        battle.FinalizeEvent();
    }

    private void RemoveParties(Quest quest)
    {
        var rival = quest._rivalGangLeaderParty;
        var ally = quest._allyGangLeaderParty;
        var rivalHenchman = quest._rivalGangLeaderHenchmanHero;
        var allyHenchman = quest._allyGangLeaderHenchmanHero;
        // Clear references before destruction can trigger more quest events or the failure consequences run.
        quest._rivalGangLeaderParty = null;
        quest._allyGangLeaderParty = null;
        quest._rivalGangLeaderHenchmanHero = null;
        quest._allyGangLeaderHenchmanHero = null;
        cleanup.RemoveWhenFree(rival, rivalHenchman);
        cleanup.RemoveWhenFree(ally, allyHenchman);
    }

    public void Abort(Quest quest)
    {
        // Let the owner try again if the mission failed to open.
        Release(quest);
        quest._isReadyToBeFinalized = false;
        quest._isFinalStage = false;
        quest._hasBetrayedQuestGiver = false;
    }
}
