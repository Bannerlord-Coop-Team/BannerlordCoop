using Common.Messaging;
using Common.Network;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.Heroes;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// Groups the players by their current clan, answers the feud and execution questions asked about player clans, and sends to their players.
/// A listener builds the grouping once with <see cref="GroupPlayersByCurrentClan"/> and passes it, the overloads without it build their own.
/// </summary>
public interface IBloodFeudPlayerClanInterface : IGameAbstraction
{
    BloodFeudPlayerClans GroupPlayersByCurrentClan();
    bool TryGetPlayerClan(Clan clan, out BloodFeudPlayerClan playerClan);
    bool HasBloodFeud(Clan playerClan, Clan clan);
    bool HasBloodFeud(BloodFeudPlayerClans playerClans, Clan playerClan, Clan clan);
    bool HasBloodFeudWithAnyPlayer(Clan clan);
    bool CanBeExecutedAutomatically(BloodFeudPlayerClans playerClans, PartyBase captorParty, Hero prisoner);
    void SendToClan(BloodFeudPlayerClan playerClan, IMessage message);
    void SendToPlayer(Player player, IMessage message);
}

internal class BloodFeudPlayerClanInterface : IBloodFeudPlayerClanInterface
{
    private readonly ISessionBloodFeudPlayerDataInterface store;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly INetwork network;

    public BloodFeudPlayerClanInterface(ISessionBloodFeudPlayerDataInterface store, IObjectManager objectManager, IPlayerManager playerManager, INetwork network)
    {
        this.store = store;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.network = network;
    }

    public BloodFeudPlayerClans GroupPlayersByCurrentClan()
    {
        var playersByClan = new Dictionary<Clan, List<Player>>();
        foreach (var player in playerManager.Players)
        {
            if (!objectManager.TryGetObject<Hero>(player.HeroId, out var hero) || hero.Clan == null) continue;

            if (!playersByClan.TryGetValue(hero.Clan, out var players))
            {
                players = new List<Player>();
                playersByClan.Add(hero.Clan, players);
            }
            players.Add(player);
        }

        var playerClans = new Dictionary<Clan, BloodFeudPlayerClan>();
        foreach (var entry in playersByClan)
        {
            var clan = entry.Key;
            if (!objectManager.TryGetId(clan, out var clanId)) continue;

            playerClans.Add(clan, new BloodFeudPlayerClan(clan, clanId, entry.Value));
        }
        return new BloodFeudPlayerClans(playerClans);
    }

    public bool TryGetPlayerClan(Clan clan, out BloodFeudPlayerClan playerClan)
    {
        return GroupPlayersByCurrentClan().TryGet(clan, out playerClan);
    }

    public bool HasBloodFeud(Clan playerClan, Clan clan)
    {
        return HasBloodFeud(GroupPlayersByCurrentClan(), playerClan, clan);
    }

    public bool HasBloodFeud(BloodFeudPlayerClans playerClans, Clan playerClan, Clan clan)
    {
        return playerClans.TryGet(playerClan, out var feudingPlayerClan) && store.HasBloodFeud(feudingPlayerClan.ClanId, clan);
    }

    public bool HasBloodFeudWithAnyPlayer(Clan clan)
    {
        return GroupPlayersByCurrentClan().All.Any(playerClan => store.HasBloodFeud(playerClan.ClanId, clan));
    }

    public bool CanBeExecutedAutomatically(BloodFeudPlayerClans playerClans, PartyBase captorParty, Hero prisoner)
    {
        return HeroExecutionRules.IsExecutable(prisoner, out _) && !IsHeldByPlayers(playerClans, captorParty, prisoner);
    }

    public void SendToClan(BloodFeudPlayerClan playerClan, IMessage message)
    {
        foreach (var player in playerClan.Players)
        {
            SendToPlayer(player, message);
        }
    }

    public void SendToPlayer(Player player, IMessage message)
    {
        if (!playerManager.TryGetPeer(player.ControllerId, out var peer)) return;

        network.Send(peer, message);
    }

    // Players decide on captives they hold or their clan's dungeons hold, and between two player clans nothing is executed automatically
    private bool IsHeldByPlayers(BloodFeudPlayerClans playerClans, PartyBase captorParty, Hero prisoner)
    {
        if (captorParty == null) return false;
        if (captorParty.LeaderHero?.IsPlayerHero() == true) return true;
        if (playerClans.TryGet(captorParty.Settlement?.OwnerClan, out _)) return true;

        return playerClans.TryGet(captorParty.MobileParty?.ActualClan, out _) && playerClans.TryGet(prisoner.Clan, out _);
    }
}
