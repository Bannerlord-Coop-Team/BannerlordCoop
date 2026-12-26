using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.Heroes.Handlers;

/// <summary>
/// Bridges a client's request to change its controlled hero's <see cref="Hero.HitPoints"/> to the
/// authoritative server. The client forwards the change; the server applies it, and the existing HitPoints
/// property sync replicates the new value back to every client.
/// </summary>
public class HeroHitPointsHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<HeroHitPointsHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPracticeBattleRegistry practiceBattles;

    public HeroHitPointsHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager,
        IPracticeBattleRegistry practiceBattles)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.practiceBattles = practiceBattles;

        // ModInformation is evaluated per call, so each side guards itself.
        messageBroker.Subscribe<HeroHitPointsChangeRequested>(Handle_HeroHitPointsChangeRequested);
        messageBroker.Subscribe<NetworkHeroHitPointsChangeRequest>(Handle_NetworkHeroHitPointsChangeRequest);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<HeroHitPointsChangeRequested>(Handle_HeroHitPointsChangeRequested);
        messageBroker.Unsubscribe<NetworkHeroHitPointsChangeRequest>(Handle_NetworkHeroHitPointsChangeRequest);
    }

    // Client: forward the request to the authoritative server.
    private void Handle_HeroHitPointsChangeRequested(MessagePayload<HeroHitPointsChangeRequested> payload)
    {
        if (ModInformation.IsServer) return;

        if (!objectManager.TryGetIdWithLogging(payload.What.Hero, out var heroId)) return;

        var practiceMapEventId = practiceBattles.IsInPracticeMission ? BattleSpawnGate.ActiveMapEventId : null;
        network.SendAll(new NetworkHeroHitPointsChangeRequest(heroId, payload.What.HitPoints, practiceMapEventId));
    }

    // Server: apply authoritatively. Setting Hero.HitPoints runs the server-side property-sync intercept,
    // which broadcasts the new value to every client (including the requester).
    private void Handle_NetworkHeroHitPointsChangeRequest(MessagePayload<NetworkHeroHitPointsChangeRequest> payload)
    {
        if (ModInformation.IsClient) return;

        var data = payload.What;

        // Setting Hero.HitPoints runs the server-side property-sync intercept; defer it to the
        // game-loop thread so the value change (and its replication) fire on the main thread.
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.HeroId, out var hero)) return;

            // The mission reports the final health while it closes. By then the party can have left that practice battle with
            // its health back, or even be in the next one.
            if (data.PracticeMapEventId != null && !IsFighting(hero, data.PracticeMapEventId)) return;

            hero.HitPoints = data.HitPoints;
        });
    }

    // Without the logging lookup, because a battle that ended is expected to be gone.
    private bool IsFighting(Hero hero, string mapEventId)
        => objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent) && hero.PartyBelongedTo?.MapEvent == mapEvent;
}
