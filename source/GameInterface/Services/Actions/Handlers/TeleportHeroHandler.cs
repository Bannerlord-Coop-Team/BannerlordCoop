using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Actions.Messages;
using GameInterface.Services.Clans;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Actions.Handlers;

internal class TeleportHeroHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<TeleportHeroHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly ICoopClanPermissions permissions;

    public TeleportHeroHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        ICoopClanPermissions permissions)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.permissions = permissions;

        messageBroker.Subscribe<HeroTeleported>(Handle_HeroTeleported);
        messageBroker.Subscribe<TeleportHero>(Handle_TeleportHero);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<HeroTeleported>(Handle_HeroTeleported);
        messageBroker.Unsubscribe<TeleportHero>(Handle_TeleportHero);
    }

    private void Handle_HeroTeleported(MessagePayload<HeroTeleported> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.Hero, out var heroId)) return;

        string targetSettlementId = null;
        if (obj.What.TargetSettlement != null && !objectManager.TryGetIdWithLogging(obj.What.TargetSettlement, out targetSettlementId)) return;

        string targetPartyId = null;
        if (obj.What.TargetParty != null && !objectManager.TryGetIdWithLogging(obj.What.TargetParty, out targetPartyId)) return;

        var message = new TeleportHero(heroId, targetSettlementId, targetPartyId, obj.What.Detail);
        network.SendAll(message);
    }

    private void Handle_TeleportHero(MessagePayload<TeleportHero> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.HeroId, out var hero)) return;

            Settlement targetSettlement = null;
            if (data.TargetSettlementId != null && !objectManager.TryGetObjectWithLogging(data.TargetSettlementId, out targetSettlement)) return;

            MobileParty targetParty = null;
            if (data.TargetPartyId != null && !objectManager.TryGetObjectWithLogging(data.TargetPartyId, out targetParty)) return;

            // Same rule as the client gate in TeleportHeroActionPatches, checked for the hero the sending peer plays.
            if (!playerManager.TryGetSenderHero(obj.Who, out var senderHero))
            {
                Logger.Warning("Ignoring a teleport of hero {HeroId} from a peer that plays no hero", hero.StringId);
                return;
            }

            // A hero that may be managed but not recalled can still be sent to a settlement.
            bool movesToSettlementOnly = targetSettlement != null && targetParty == null;
            bool canRecall = permissions.CanRecallHero(senderHero, hero);
            bool canSendToSettlement = movesToSettlementOnly && permissions.CanManageHero(senderHero, hero);
            if (!canRecall && !canSendToSettlement)
            {
                Logger.Warning("Ignoring a teleport of hero {HeroId} from a peer that cannot manage it", hero.StringId);
                return;
            }

            TeleportHeroAction.ApplyInternal(hero, targetSettlement, targetParty, data.Detail);

            messageBroker.Publish(this, new ClanManagementChanged(hero.Clan, ClanManagementRefresh.Members));
        });
    }
}
