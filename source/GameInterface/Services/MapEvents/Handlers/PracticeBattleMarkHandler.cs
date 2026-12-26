using Common;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players.Messages;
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
    private readonly IPracticeBattleRegistry practiceBattles;
    private readonly IEncounterMenuConditionRefresher menuRefresher;

    public PracticeBattleMarkHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPracticeBattleRegistry practiceBattles,
        IEncounterMenuConditionRefresher menuRefresher)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.practiceBattles = practiceBattles;
        this.menuRefresher = menuRefresher;

        messageBroker.Subscribe<PlayerEnteredCampaign>(Handle_PlayerEnteredCampaign);
        messageBroker.Subscribe<NetworkPracticeBattleMarked>(Handle_NetworkPracticeBattleMarked);
        messageBroker.Subscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerEnteredCampaign>(Handle_PlayerEnteredCampaign);
        messageBroker.Unsubscribe<NetworkPracticeBattleMarked>(Handle_NetworkPracticeBattleMarked);
        messageBroker.Unsubscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
    }

    // [Server, game thread]
    private void Handle_PlayerEnteredCampaign(MessagePayload<PlayerEnteredCampaign> payload)
    {
        foreach (var mapEvent in Campaign.Current.MapEventManager.MapEvents.Where(practiceBattles.IsPractice))
        {
            if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
                network.Send(payload.What.Peer, new NetworkPracticeBattleMarked(mapEventId));
        }
    }

    // [Client] Marks the battle the server says is a practice battle.
    private void Handle_NetworkPracticeBattleMarked(MessagePayload<NetworkPracticeBattleMarked> payload)
    {
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(mapEventId, out MapEvent mapEvent)) return;
            if (practiceBattles.IsPractice(mapEvent)) return;

            practiceBattles.Mark(mapEvent);
            // A returning player's battle menu opened before the mark, so its text warns of a war.
            menuRefresher.ReopenBattleMenu(mapEvent);
        }, context: nameof(Handle_NetworkPracticeBattleMarked));
    }

    // [Client] Raised for every battle mission, so an ordinary battle replaces the practice battle fought before it.
    private void Handle_PlayerEnteredBattle(MessagePayload<PlayerEnteredBattle> payload)
        => practiceBattles.EnterMission(payload.What.MapEvent);
}
