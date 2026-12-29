using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEventSides;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Drives the unstarted server quest and removes its parties when it ends.</summary>
internal interface IVillageCommonsWorldEventService
{
    void HourlyTick();
    void BattleStarted(MapEvent battle);
    void BattleEnded(MapEvent battle);
    void PartyDestroyed(MobileParty party, PartyBase destroyer);
    void End(Quest quest);
}

/// <summary>Tracks the owner's participation across joins, capture and retreat.</summary>
internal class VillageCommonsWorldEventService : IVillageCommonsWorldEventService, IHandler
{
    private readonly IMessageBroker broker;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IVillageCommonsParties parties;
    private readonly IRetreatedMapEventPartyTracker retreats;
    private readonly Dictionary<Quest, MapEvent> ownerBattles = new();
    private readonly IScriptedPartyJoinScope joins;

    public VillageCommonsWorldEventService(IMessageBroker broker, IOutcomeDispatcher dispatcher,
        IVillageCommonsParties parties, IRetreatedMapEventPartyTracker retreats, IScriptedPartyJoinScope joins)
    {
        this.broker = broker;
        this.dispatcher = dispatcher;
        this.parties = parties;
        this.retreats = retreats;
        this.joins = joins;
        broker.Subscribe<PlayerJoinedBattle>(Joined);
    }

    public void Dispose()
    {
        broker.Unsubscribe<PlayerJoinedBattle>(Joined);
        ownerBattles.Clear();
    }

    public void HourlyTick()
    {
        var withoutParty = new List<Quest>();
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            if (quest.QuestDueTime.IsPast)
            {
                quest.CompleteQuestWithTimeOut();
                return;
            }

            if (MobileParty.MainParty == null)
                withoutParty.Add(quest);
            else
                TickParties(quest);
        });

        // A captive owner's scope clears MainParty. Run the AI encounter in the ordinary campaign context
        // because vanilla reads PartyBase.MainParty on both start and teardown. PartyDestroyed restores the owner.
        foreach (var quest in withoutParty)
            GameThread.RunSafe(() => TickParties(quest));
    }

    private void TickParties(Quest quest)
    {
        var rival = quest._rivalMobileParty;
        var battle = rival?.MapEvent;
        // Vanilla reads the rival's battle start time whenever this flag is set.
        if (battle == null) quest._battleStarted = false;
        if (quest._battleStarted && !battle.IsStagedAiBattle()) return;

        quest.HourlyTick();
        if (quest.IsOngoing && rival == null && quest._rivalMobileParty != null)
            parties.TrackAndSend(quest);
    }

    public void BattleStarted(MapEvent battle)
    {
        // The shared relay already sends coercion to OnMapEventStarted.
        if (battle.IsForcingSupplies || battle.IsForcingVolunteers) return;
        dispatcher.RunAsOwners<Quest>(quest => JoinEscort(quest, battle));
    }

    private void Joined(MessagePayload<PlayerJoinedBattle> payload)
    {
        if (payload.Who is not MapEvent battle) return;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            if (quest._rivalMobileParty?.MapEvent != battle) return;

            // The server sees the actual join, while the owner's join_encounter menu is local.
            if (quest._battleStarted && battle.IsInvulnerable && battle.ContainsPlayerParty())
                battle.IsInvulnerable = false;

            JoinEscort(quest, battle);
        });
    }

    private void JoinEscort(Quest quest, MapEvent battle)
    {
        var owner = Hero.MainHero.PartyBelongedTo?.Party;
        var rival = quest._rivalMobileParty;
        if (owner?.MapEvent != battle || rival?.MapEvent != battle) return;

        ownerBattles[quest] = battle;
        var herders = quest._herdersMobileParty;
        if (owner.MapEventSide != rival.MapEventSide && herders?.IsActive == true && herders.MapEvent == null)
        {
            using (joins.Enter(herders.Party))
                herders.Party.MapEventSide = owner.MapEventSide;
        }
    }

    public void BattleEnded(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        if (!ownerBattles.TryGetValue(quest, out var joined) || joined != battle) return;

        BattleSideEnum SideOf(MobileParty party) => party?.MapEvent == battle ? party.Party.Side : BattleSideEnum.None;
        var owner = Hero.MainHero.PartyBelongedTo;
        var won = OwnerWon(owner: SideOf(owner), rival: SideOf(quest._rivalMobileParty),
            winner: battle.WinningSide, retreated: retreats.IsRetreated(battle, owner?.Party));
        FinishFight(quest, won);
    });

    internal static bool OwnerWon(BattleSideEnum owner, BattleSideEnum rival, BattleSideEnum winner, bool retreated) =>
        !retreated && winner != BattleSideEnum.None && owner == winner &&
        rival != BattleSideEnum.None && rival != winner;

    public void PartyDestroyed(MobileParty party, PartyBase destroyer)
    {
        if (!party.IsCurrentlyUsedByAQuest) return;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            // DestroyPartyAction calls this before removing the party. Don't destroy it again in OnFinalize.
            if (party == quest._herdersMobileParty)
            {
                quest._herdersMobileParty = null;
                FinishFight(quest, false);
            }
            else if (party == quest._rivalMobileParty)
            {
                quest._rivalMobileParty = null;
                var owner = Hero.MainHero.PartyBelongedTo?.Party;
                var won = destroyer != null && (destroyer == owner || destroyer == quest._herdersMobileParty?.Party);
                FinishFight(quest, won);
            }
        });
    }

    private static void FinishFight(Quest quest, bool won)
    {
        if (won)
        {
            quest.AddLog(quest.SuccessWitHWinningTheFightQuestLogText);
            quest.CompleteQuestWithSuccess();
        }
        else
        {
            quest.CompleteQuestWithFail(quest.FailWithLosingTheFightQuestLogText);
        }
    }

    public void End(Quest quest)
    {
        ownerBattles.Remove(quest);
        parties.Remove(quest);
    }
}
