using Common;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>[Client] Marks the running battle the server says is a practice battle.</summary>
internal class PracticeBattleMarkHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;
    private readonly IEncounterMenuConditionRefresher menuRefresher;

    public PracticeBattleMarkHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPracticeBattleRegistry practiceBattleRegistry,
        IEncounterMenuConditionRefresher menuRefresher)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.practiceBattleRegistry = practiceBattleRegistry;
        this.menuRefresher = menuRefresher;

        messageBroker.Subscribe<NetworkPracticeBattleMarked>(Handle_NetworkPracticeBattleMarked);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkPracticeBattleMarked>(Handle_NetworkPracticeBattleMarked);
    }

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
}
