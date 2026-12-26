using Common;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players.Messages;
using LiteNetLib;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>Marks are not saved, so a player who enters the campaign has none. The server sends that player the mark of every
/// running practice battle, to come back into or to join. A battle that starts later brings its mark along.</summary>
internal class PracticeBattleMarkHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;
    private readonly IEncounterMenuConditionRefresher menuRefresher;

    public PracticeBattleMarkHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPracticeBattleRegistry practiceBattleRegistry,
        IEncounterMenuConditionRefresher menuRefresher)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.practiceBattleRegistry = practiceBattleRegistry;
        this.menuRefresher = menuRefresher;

        messageBroker.Subscribe<PlayerReadyForWorldState>(Handle_PlayerReadyForWorldState);
        messageBroker.Subscribe<NetworkPracticeBattleMarked>(Handle_NetworkPracticeBattleMarked);
        messageBroker.Subscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Subscribe<BattleMissionEnded>(Handle_BattleMissionEnded);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerReadyForWorldState>(Handle_PlayerReadyForWorldState);
        messageBroker.Unsubscribe<NetworkPracticeBattleMarked>(Handle_NetworkPracticeBattleMarked);
        messageBroker.Unsubscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Unsubscribe<BattleMissionEnded>(Handle_BattleMissionEnded);
    }

    // [Server, game thread]
    private void Handle_PlayerReadyForWorldState(MessagePayload<PlayerReadyForWorldState> payload)
        => SendMarks(payload.What.Peer, Campaign.Current.MapEventManager.MapEvents);

    /// <summary>[Server] Tells the player which of the battles are practice.</summary>
    internal void SendMarks(NetPeer peer, IEnumerable<MapEvent> mapEvents)
    {
        foreach (var mapEvent in mapEvents.Where(practiceBattleRegistry.IsPractice))
        {
            if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
                network.Send(peer, new NetworkPracticeBattleMarked(mapEventId));
        }
    }

    // [Client] Marks the battle the server says is a practice battle.
    private void Handle_NetworkPracticeBattleMarked(MessagePayload<NetworkPracticeBattleMarked> payload)
    {
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(mapEventId, out MapEvent mapEvent)) return;
            if (practiceBattleRegistry.IsPractice(mapEvent)) return;

            practiceBattleRegistry.Mark(mapEvent);
            // A returning player's battle menu opened before the mark, so its text warns of a war.
            menuRefresher.ReopenBattleMenu(mapEvent);
        }, context: nameof(Handle_NetworkPracticeBattleMarked));
    }

    // [Client] Raised for every battle mission, so an ordinary battle replaces the practice battle fought before it.
    private void Handle_PlayerEnteredBattle(MessagePayload<PlayerEnteredBattle> payload)
    {
        var mapEvent = payload.What.MapEvent;
        if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
            practiceBattleRegistry.EnterMission(mapEventId, mapEvent);
    }

    // [Client] Raised once the mission sent its last health report, which still names the practice battle.
    private void Handle_BattleMissionEnded(MessagePayload<BattleMissionEnded> payload)
        => practiceBattleRegistry.LeaveMission(payload.What.MapEventId);
}
