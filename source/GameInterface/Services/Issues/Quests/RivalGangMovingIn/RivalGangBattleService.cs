using Common.Logging;
using Common.Network;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Owns the temporary parties and the player's reserve until a result or disconnect.</summary>
internal interface IRivalGangBattleService
{
    void Start(Quest quest);
    bool Finish(Quest quest, bool won, bool betrayed);
    bool AwaitingHandIn(Quest quest);
    void Interrupt(Quest quest);
    void Abort(Quest quest);
    bool IsGangFight(MapEvent battle);
    void Release(Quest quest);
    void SyncData(IDataStore store);
    void RecoverAfterLoad();
}

/// <inheritdoc/>
internal sealed class RivalGangBattleService : IRivalGangBattleService
{
    private static readonly ILogger Logger = LogManager.GetLogger<RivalGangBattleService>();
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly IPlayerManager players;
    private readonly INetwork network;
    private List<RivalGangFight> fights = new();

    public RivalGangBattleService(IObjectManager objects, IIssueOwnerResolver owners, IPlayerManager players, INetwork network)
    {
        this.objects = objects;
        this.owners = owners;
        this.players = players;
        this.network = network;
    }

    public void Start(Quest quest)
    {
        if (AwaitingHandIn(quest))
        {
            if (!quest._isFinalStage) OpenHandIn(quest);
            return;
        }
        if (fights.Any(f => f.Quest == quest)) return;
        var owner = Hero.MainHero;
        var party = owner?.PartyBelongedTo;
        if (party == null || quest._questSettlement == null || party.CurrentSettlement != quest._questSettlement ||
            party.MapEvent != null || owner.IsWounded || !quest._preparationCompletionTime.IsPast || !CampaignTime.Now.IsNightTime ||
            quest.QuestDueTime.IsPast || quest._questSettlement.SiegeEvent != null)
        {
            Send(quest, RivalGangNotice.Refused);
            return;
        }

        try
        {
            quest.CreateRivalGangLeaderParty();
            quest.CreateAllyGangLeaderParty();
            quest._preparationsComplete = true;
            quest._sentTroops.Clear();
            var original = party.MemberRoster.GetTroopRoster().Where(t => !t.Character.IsPlayerCharacter).ToList();
            try
            {
                quest.PreparePlayerParty();
            }
            catch
            {
                // No mission ran. A fighter not yet added to the roster must not count as a casualty.
                quest._allPlayerTroops = original;
                quest._sentTroops.Clear();
                party.MemberRoster.RemoveIf(t => !t.Character.IsPlayerCharacter);
                fights.Add(new RivalGangFight(quest, owner, party));
                throw;
            }
            fights.Add(new RivalGangFight(quest, owner, party));
            quest._isFinalStage = true;
            quest._isReadyToBeFinalized = true;
            var battle = FieldBattleEventComponent.CreateFieldBattleEvent(party.Party, quest._rivalGangLeaderParty.Party).MapEvent;
            quest._allyGangLeaderParty.MapEventSide = battle.AttackerSide;
            if (Send(quest, RivalGangNotice.Fight)) return;
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not start the gang fight for {quest}", quest.StringId);
        }

        Abort(quest);
        Send(quest, RivalGangNotice.Refused);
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
             !objects.TryGetIdWithLogging(quest._rivalGangLeaderHenchmanHero, out rivalHenchman))) return false;
        if (notice != RivalGangNotice.Refused &&
            !objects.TryGetIdWithLogging(quest._allyGangLeaderHenchmanHero, out allyHenchman)) return false;

        network.Send(peer, new NetworkRivalGangBattle(giverId, issue.StringId, notice,
            rival, ally, rivalHenchman, allyHenchman));
        return true;
    }

    public bool Finish(Quest quest, bool won, bool betrayed)
    {
        var fight = fights.Find(f => f.Quest == quest);
        if (fight == null || fight.AwaitingHandIn) return false;
        var battle = fight.Party.MapEvent;
        if (battle == null || battle.IsFinalized || battle != quest._rivalGangLeaderParty?.MapEvent ||
            battle != fight.Ally.MapEvent || fight.Owner.PartyBelongedTo != fight.Party)
        {
            Abort(quest);
            Send(quest, RivalGangNotice.Refused);
            return false;
        }

        quest._hasBetrayedQuestGiver = betrayed;
        fight.AwaitingHandIn = won && !betrayed;
        Restore(fight, won ? BattleState.AttackerVictory : BattleState.DefenderVictory);
        if (fight.AwaitingHandIn) OpenHandIn(quest);
        return true;
    }

    private void OpenHandIn(Quest quest)
    {
        quest._isFinalStage = Send(quest, RivalGangNotice.HandIn);
        if (!quest._isFinalStage) Send(quest, RivalGangNotice.Refused);
    }

    public bool AwaitingHandIn(Quest quest) => fights.Any(f => f.Quest == quest && f.AwaitingHandIn);

    public void Release(Quest quest)
    {
        var fight = fights.Find(f => f.Quest == quest);
        if (fight == null) return;
        Restore(fight, BattleState.None);
        fights.Remove(fight);
    }

    private static void Restore(RivalGangFight fight, BattleState result)
    {
        if (fight.Troops == null) return;
        using var scope = new MainHeroSubstitutionScope(fight.Owner, fight.Party);
        var quest = fight.Quest;
        // Casualties have already changed the five fighters through MapEventPartyHandler.
        quest.HandlePlayerTroops();
        fight.Troops = null;
        try
        {
            var battle = fight.Party.MapEvent;
            if (battle != null && !battle.IsFinalized && battle == quest._rivalGangLeaderParty?.MapEvent)
            {
                // The setter commits field battle loot and captivity. This mission only needs the winner for FinalizeEvent.
                battle._battleState = result;
                battle.FinalizeEvent();
            }
        }
        finally
        {
            fight.Party.SetPartyEngineer(fight.Engineer);
            fight.Party.SetPartyScout(fight.Scout);
            fight.Party.SetPartyQuartermaster(fight.Quartermaster);
            fight.Party.SetPartySurgeon(fight.Surgeon);
        }
    }

    public bool IsGangFight(MapEvent battle) => battle != null && fights.Any(f =>
        f.Party.MapEvent == battle && f.Quest._rivalGangLeaderParty?.MapEvent == battle);

    public void Interrupt(Quest quest)
    {
        if (AwaitingHandIn(quest))
        {
            // Selecting the giver's ready line again reopens just the earned hand-in.
            quest._isFinalStage = false;
            return;
        }
        Abort(quest);
    }

    public void Abort(Quest quest)
    {
        // An interrupted mission can be retried from the giver's night dialogue.
        Release(quest);
        quest.OnFinalize();
        quest._rivalGangLeaderParty = null;
        quest._allyGangLeaderParty = null;
        quest._rivalGangLeaderHenchmanHero = null;
        quest._allyGangLeaderHenchmanHero = null;
        quest._isReadyToBeFinalized = false;
        quest._isFinalStage = false;
        quest._hasBetrayedQuestGiver = false;
    }

    public void SyncData(IDataStore store)
    {
        store.SyncData("_coop_rival_gang_fights", ref fights);
        if (store.IsLoading) fights ??= new List<RivalGangFight>();
    }

    public void RecoverAfterLoad()
    {
        // The server's unstarted mirrors don't get InitializeQuestOnGameLoad through QuestManager.
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (!(issue.IssueQuest is Quest quest)) continue;
            quest.InitializeQuestSettlement();
            quest._allPlayerTroops ??= new List<TroopRosterElement>();
            quest._sentTroops ??= new List<CharacterObject>();
        }

        // A server restart cannot resume the owner's local mission.
        foreach (var fight in fights.ToArray())
        {
            fight.BindAfterLoad();
            using var scope = new MainHeroSubstitutionScope(fight.Owner, fight.Party);
            Interrupt(fight.Quest);
        }
    }
}
