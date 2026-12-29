using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEventSides;
using LiteNetLib;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Pairs the owner's choice with the next battle request and resolves the ambush on the server.</summary>
internal interface ISnareTheWealthyBattleService
{
    void PrepareBattle(NetPeer peer, Quest quest, Hero hero, MobileParty owner, Choice choice);
    SnareTheWealthyBattleSetup TakePending(NetPeer peer);
    bool FinishBattleCreation(SnareTheWealthyBattleSetup setup, MapEvent battle);
    void BattleStarted(MapEvent battle);
    void BattleEnded(MapEvent battle);
    void Forget(Quest quest);
}

/// <inheritdoc/>
internal sealed class SnareTheWealthyBattleService : ISnareTheWealthyBattleService, IHandler
{
    private readonly IMessageBroker broker;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IMapEventInitializationBarrier initialization;
    private readonly IRetreatedMapEventPartyTracker retreats;
    private readonly IScriptedPartyJoinScope joins;
    private readonly Dictionary<NetPeer, SnareTheWealthyBattleSetup> pendingBattles = new(ReferenceComparer<NetPeer>.Instance);
    private readonly HashSet<(Quest Quest, MapEvent Battle)> ownerBattles = new();

    public SnareTheWealthyBattleService(IMessageBroker broker, IOutcomeDispatcher dispatcher,
        IMapEventInitializationBarrier initialization, IRetreatedMapEventPartyTracker retreats,
        IScriptedPartyJoinScope joins, IQuestFeatureFlag feature)
    {
        this.broker = broker;
        this.dispatcher = dispatcher;
        this.initialization = initialization;
        this.retreats = retreats;
        this.joins = joins;
        if (feature.IsEnabled) broker.Subscribe<PlayerJoinedBattle>(Joined);
    }

    public void Dispose()
    {
        broker.Unsubscribe<PlayerJoinedBattle>(Joined);
        pendingBattles.Clear();
        ownerBattles.Clear();
    }

    public void PrepareBattle(NetPeer peer, Quest quest, Hero hero, MobileParty owner, Choice choice) =>
        pendingBattles[peer] = new SnareTheWealthyBattleSetup(quest, hero, owner, choice);

    public SnareTheWealthyBattleSetup TakePending(NetPeer peer)
    {
        if (!pendingBattles.TryGetValue(peer, out var setup)) return null;
        pendingBattles.Remove(peer);
        return setup;
    }

    public bool FinishBattleCreation(SnareTheWealthyBattleSetup setup, MapEvent battle)
    {
        // Registration can abort after OnMapEventStarted and return the detached event.
        if (battle != null && setup.Attacker.MapEvent == battle && setup.Defender.MapEvent == battle &&
            initialization.IsCommitted(battle)) return true;

        ownerBattles.RemoveWhere(entry => entry.Quest == setup.Escort &&
            (entry.Battle == battle || !initialization.IsCommitted(entry.Battle)));
        setup.RollBack();
        return false;
    }

    public void Forget(Quest quest)
    {
        ownerBattles.RemoveWhere(entry => entry.Quest == quest);
        var peer = pendingBattles.FirstOrDefault(entry => entry.Value.Escort == quest).Key;
        if (peer != null) pendingBattles.Remove(peer);
    }

    public void BattleStarted(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        var owner = Hero.MainHero.PartyBelongedTo;
        if (quest._caravanParty == null || owner?.MapEvent != battle) return;
        ownerBattles.Add((quest, battle));
        SnareTheWealthyBattleSetup.JoinThirdParty(quest, battle, owner, joins);
    });

    private void Joined(MessagePayload<PlayerJoinedBattle> payload)
    {
        if (payload.Who is MapEvent battle) BattleStarted(battle);
    }

    public void BattleEnded(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        // A retreat can free the owner to start a second encounter before the first ends.
        var joined = ownerBattles.Remove((quest, battle));
        var caravan = quest._caravanParty;
        if (caravan == null || (!joined && caravan.MapEvent != battle)) return;

        var owner = Hero.MainHero.PartyBelongedTo;
        var stillFighting = joined && owner?.IsActive == true && owner.Party.NumberOfAllMembers > 0 &&
            !retreats.IsRetreated(battle, owner.Party);
        // An empty ally still fought on its side. Vanilla removes it after OnMapEventEnded.
        BattleSideEnum SideOf(MobileParty party) => party?.MapEvent == battle ? party.Party.Side : BattleSideEnum.None;

        switch (Classify(quest._playerChoice, SideOf(owner), SideOf(caravan), SideOf(quest._gangParty),
            battle.WinningSide, stillFighting))
        {
            case SnareTheWealthyBranch.RobbedCaravan: quest.OnSuccess1(); break;
            case SnareTheWealthyBranch.LostEscort: quest.OnFail1(); break;
            case SnareTheWealthyBranch.SavedCaravan: quest.OnFail2(); break;
            case SnareTheWealthyBranch.TookEverything: quest.OnFail3(); break;
            case SnareTheWealthyBranch.LostWithGang: quest.OnFail4(); break;
            case SnareTheWealthyBranch.LostWithCaravan: quest.OnFail5(); break;
            case SnareTheWealthyBranch.LostAgainstBoth: quest.OnFail6(); break;
        }
    });

    internal static SnareTheWealthyBranch Classify(Choice choice, BattleSideEnum owner, BattleSideEnum caravan,
        BattleSideEnum gang, BattleSideEnum winner, bool ownerStillFighting)
    {
        if (caravan == BattleSideEnum.None || gang == BattleSideEnum.None)
            return SnareTheWealthyBranch.LostEscort;

        // The owner always defends against the party that opens the ambush.
        var expected = SnareTheWealthyBattleSetup.SidesFor(choice);
        var foughtAsChosen = owner == BattleSideEnum.Defender && caravan == expected.Caravan && gang == expected.Gang;
        var won = foughtAsChosen && ownerStillFighting && winner == owner;
        return choice switch
        {
            Choice.SidedWithGang => won ? SnareTheWealthyBranch.RobbedCaravan : SnareTheWealthyBranch.LostWithGang,
            Choice.SidedWithCaravan => won ? SnareTheWealthyBranch.SavedCaravan : SnareTheWealthyBranch.LostWithCaravan,
            Choice.BetrayedBoth => won ? SnareTheWealthyBranch.TookEverything : SnareTheWealthyBranch.LostAgainstBoth,
            _ => SnareTheWealthyBranch.LostEscort,
        };
    }
}
