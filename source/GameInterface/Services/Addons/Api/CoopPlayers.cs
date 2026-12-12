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

    public bool IsConnected(object heroOrParty) => heroOrParty switch
    {
        Hero hero => playerManager.TryGetPlayer(hero, out var player) && playerManager.IsConnected(player),
        MobileParty party => playerManager.TryGetPlayer(party, out var player) && playerManager.IsConnected(player),
        _ => false,
    };

    public bool IsSenderControllingHero(object sender, string heroId) => playerManager.IsSenderControllingHero(sender, heroId);

    public bool IsSenderControllingParty(object sender, string mobilePartyId) => playerManager.IsSenderControllingParty(sender, mobilePartyId);

    public bool TryGetSenderHeroId(object sender, out string heroId)
    {
        heroId = null;
        // The current controller, so a stale peer of a player that reconnected stands for nobody.
        if (!(sender is NetPeer peer) ||
            !playerManager.TryGetCurrentController(peer, out var controllerId) ||
            !playerManager.TryGetPlayer(controllerId, out var player)) return false;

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
        var player = playerManager.Players.FirstOrDefault(registered => registered.HeroId == heroId);
        if (player == null || !playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out var peer)) return false;

        peerTerminator.DisconnectWithMessage(peer, reason);
        return true;
    }
}
