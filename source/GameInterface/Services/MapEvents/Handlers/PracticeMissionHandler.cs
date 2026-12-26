using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>[Client] Tells the practice registry which battle's mission the player is in.</summary>
internal class PracticeMissionHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;

    public PracticeMissionHandler(IMessageBroker messageBroker, IObjectManager objectManager, IPracticeBattleRegistry practiceBattleRegistry)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.practiceBattleRegistry = practiceBattleRegistry;

        messageBroker.Subscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Subscribe<BattleMissionEnded>(Handle_BattleMissionEnded);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Unsubscribe<BattleMissionEnded>(Handle_BattleMissionEnded);
    }

    // Raised for every battle mission, so an ordinary battle replaces the practice battle fought before it.
    private void Handle_PlayerEnteredBattle(MessagePayload<PlayerEnteredBattle> payload)
    {
        var mapEvent = payload.What.MapEvent;
        if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
            practiceBattleRegistry.EnterMission(mapEventId, mapEvent);
    }

    // Raised once the mission sent its last health report, which still names the practice battle.
    private void Handle_BattleMissionEnded(MessagePayload<BattleMissionEnded> payload)
        => practiceBattleRegistry.LeaveMission(payload.What.MapEventId);
}
