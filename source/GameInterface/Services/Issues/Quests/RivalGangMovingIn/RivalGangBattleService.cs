using Common.Logging;
using Common.Network;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.MapEventSides.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Owns the temporary gangs until the quest ends or the owner disconnects.</summary>
internal interface IRivalGangBattleService
{
    void Start(Quest quest);
    bool Finish(Quest quest, bool won, bool betrayed);
    bool AwaitingHandIn(Quest quest);
    void Dismiss(Quest quest);
    void Route(NetPeer peer, MapEventParty party, UniqueTroopDescriptor troop);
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
    private readonly List<RivalGangFight> fights = new();
    private List<RivalGangFight> loaded;

    public RivalGangBattleService(IObjectManager objects, IIssueOwnerResolver owners, IPlayerManager players, INetwork network)
    {
        this.objects = objects;
        this.owners = owners;
        this.players = players;
        this.network = network;
    }

    public void Start(Quest quest)
    {
        if (fights.Any(f => f.Quest == quest)) return;
        var owner = Hero.MainHero;
        var party = owner?.PartyBelongedTo;
        if (party == null || quest._questSettlement == null || party.CurrentSettlement != quest._questSettlement ||
            party.MapEvent != null || party.AttachedTo != null || party.AttachedParties.Count > 0 ||
            owner.IsWounded || !quest._preparationCompletionTime.IsPast || !CampaignTime.Now.IsNightTime ||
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
            fights.Add(new RivalGangFight(quest, owner, party));
            quest._isFinalStage = true;
            quest._isReadyToBeFinalized = true;
            var battle = FieldBattleEventComponent.CreateFieldBattleEvent(party.Party, quest._rivalGangLeaderParty.Party).MapEvent;
            var ally = quest._allyGangLeaderParty.Party;
            MapEventSidePatches.JoinWithPlayer(ally, battle.AttackerSide);
            if (ally.MapEventSide == battle.AttackerSide && battle.AttackerSide.Parties.Any(p => p.Party == ally) &&
                Send(quest, RivalGangNotice.Fight)) return;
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
             !objects.TryGetIdWithLogging(quest._rivalGangLeaderHenchmanHero, out rivalHenchman) ||
             !objects.TryGetIdWithLogging(quest._allyGangLeaderHenchmanHero, out allyHenchman))) return false;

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
        EndBattle(fight, won ? BattleState.AttackerVictory : BattleState.DefenderVictory);
        if (fight.AwaitingHandIn) Send(quest, RivalGangNotice.HandIn);
        return true;
    }

    public bool AwaitingHandIn(Quest quest) => fights.Any(f => f.Quest == quest && f.AwaitingHandIn);

    public void Route(NetPeer peer, MapEventParty party, UniqueTroopDescriptor troop)
    {
        var battle = party.Party.MapEvent;
        if (battle == null || battle.IsFinalized) return;
        var fight = fights.Find(f => !f.AwaitingHandIn && f.Party.MapEvent == battle && f.Ally.MapEvent == battle);
        if (fight == null) return;
        var issue = IssueManager.GetIssueOfQuest(fight.Quest);
        if (issue == null ||
            !owners.TryResolveRequestingOwner(issue, peer, out _, out _, out var owner) || owner != fight.Party ||
            party.Troops == null || !party.Troops._elementDictionary.TryGetValue(troop, out var fighter) ||
            fighter.IsKilled || fighter.IsWounded || fighter.IsRouted) return;

        party.OnTroopRouted(troop);
    }

    public void Release(Quest quest)
    {
        var fight = fights.Find(f => f.Quest == quest);
        if (fight == null) return;
        fights.Remove(fight);
        EndBattle(fight, BattleState.None);
    }

    private static void EndBattle(RivalGangFight fight, BattleState result)
    {
        var battle = fight.Party.MapEvent;
        if (battle == null || battle.IsFinalized || battle != fight.Quest._rivalGangLeaderParty?.MapEvent) return;
        using var scope = new MainHeroSubstitutionScope(fight.Owner, fight.Party);
        // Score hits arrive before the result. Commit just the owner's hit XP. The BattleState setter
        // would also run field battle rewards, loot and captivity for the whole campaign party.
        var owner = battle.AttackerSide.Parties.FirstOrDefault(p => p.Party == fight.Party.Party);
        try
        {
            if (owner?.Troops != null) owner.CommitXpGain();
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not apply gang fight XP for {quest}", fight.Quest.StringId);
        }
        battle._battleState = result;
        battle.FinalizeEvent();
    }

    public bool IsGangFight(MapEvent battle) => battle != null && fights.Any(f =>
        f.Party.MapEvent == battle && f.Quest._rivalGangLeaderParty?.MapEvent == battle);

    public void Dismiss(Quest quest)
    {
        // Disconnect dismissal bypasses QuestBase.FinalizeQuest. Loaded battles are cleaned separately.
        if (fights.Any(f => f.Quest == quest)) quest.OnFinalize();
    }

    public void Abort(Quest quest)
    {
        // Let the owner try again if the mission failed to open.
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
        var saved = store.IsLoading ? null : fights;
        store.SyncData("_coop_rival_gang_fights", ref saved);
        if (store.IsLoading) loaded = saved;
    }

    public void RecoverAfterLoad()
    {
        // The issue can already be dismissed. Only destroy the parties once loaded battles have detached them.
        if (loaded == null) return;
        foreach (var fight in loaded)
        {
            try
            {
                fight.BindAfterLoad();
                fight.Quest.OnFinalize();
            }
            catch (Exception e)
            {
                Logger.Error(e, "Could not clean up the loaded gang fight for {quest}", fight.Quest?.StringId);
            }
        }
        loaded = null;
    }
}
