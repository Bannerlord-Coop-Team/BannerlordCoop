using Common.Network;
using Coop.Api;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopPlayers"/>
internal class CoopPlayers : ICoopPlayers
{
    private readonly IPlayerManager playerManager;
    private readonly IObjectManager objectManager;
    private readonly ICoopNetwork network;
    private readonly IPeerTerminator peerTerminator;

    public CoopPlayers(IPlayerManager playerManager, IObjectManager objectManager, ICoopNetwork network, IPeerTerminator peerTerminator)
    {
        this.playerManager = playerManager;
        this.objectManager = objectManager;
        this.network = network;
        this.peerTerminator = peerTerminator;
    }

    public IReadOnlyCollection<string> HeroIds => playerManager.Players.Select(player => player.HeroId).ToArray();

    public bool IsPlayerControlled(object obj) => playerManager.Contains(obj);

    public bool IsConnected(string heroId) =>
        playerManager.TryGetPlayerByHeroId(heroId, out var player) && playerManager.IsConnected(player);

    public bool IsSenderControllingHero(object sender, string heroId) => playerManager.IsSenderControllingHero(sender, heroId);

    public bool IsSenderControllingParty(object sender, string mobilePartyId) => playerManager.IsSenderControllingParty(sender, mobilePartyId);

    public bool TryGetSenderHeroId(object sender, out string heroId)
    {
        heroId = null;
        // Only the current peer, so a stale peer of a player that reconnected stands for nobody.
        if (sender is not NetPeer peer || !playerManager.TryGetCurrentPlayer(peer, out var player)) return false;

        heroId = player.HeroId;
        return true;
    }

    public bool TryActAsPlayer(string heroId, out IDisposable scope)
    {
        scope = null;
        if (!objectManager.TryGetObject<Hero>(heroId, out var hero) || !playerManager.TryGetPlayer(hero, out var player))
            return false;

        // A player between parties, such as one still being created, acts with only their hero.
        objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party);
        scope = new MainHeroSubstitutionScope(hero, party);
        return true;
    }

    public bool ShowMessage(string heroId, string text) => network.SendToPlayer(heroId, new SendInformationMessage(text));

    public bool Disconnect(string heroId, string reason)
    {
        if (!playerManager.TryGetPlayerByHeroId(heroId, out var player) ||
            !playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out var peer)) return false;

        peerTerminator.DisconnectWithMessage(peer, reason);
        return true;
    }
}
