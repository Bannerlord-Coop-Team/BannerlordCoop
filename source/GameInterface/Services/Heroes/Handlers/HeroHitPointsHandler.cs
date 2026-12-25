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

    public HeroHitPointsHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;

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

        network.SendAll(new NetworkHeroHitPointsChangeRequest(heroId, payload.What.HitPoints, BattleSpawnGate.IsPracticeBattleActive));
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

            // The mission reports the final health while it closes, which can be after the party left the practice battle
            // and got its health back.
            if (data.IsFromPracticeBattle && !PracticeBattles.IsPracticeBattle(hero.PartyBelongedTo?.MapEvent)) return;

            hero.HitPoints = data.HitPoints;
        });
    }
}
