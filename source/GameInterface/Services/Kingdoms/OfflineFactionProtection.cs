using GameInterface.Configuration;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;

namespace GameInterface.Services.Kingdoms;

/// <summary>
/// Decides whether the server refuses a kingdom decision that would change the diplomacy of a
/// player faction while none of its players are online.
/// </summary>
public interface IOfflineFactionProtection
{
    /// <summary>
    /// Server only. Finds the player-ruled kingdom or independent player clan with no connected
    /// player whose stance a decision would change, unless a connected player clan made it.
    /// <see cref="ModOptions.BlockAiWarDeclarationsOnOfflinePlayers"/> protects a faction from being
    /// pulled into a war, and <see cref="ModOptions.BlockAiDiplomacyOnOfflinePlayers"/> from any
    /// war, peace, alliance, call to war or trade agreement.
    /// </summary>
    /// <param name="decision">The decision about to be added.</param>
    /// <param name="proposerClan">The clan that made the decision. For an offer the server redirected to a
    /// player kingdom, this is the proposer of the original decision, not the kingdom's ruling clan.</param>
    /// <param name="options">The server's options.</param>
    /// <returns>The protected faction when the decision is refused, otherwise null.</returns>
    IFaction FindProtectedFaction(KingdomDecision decision, Clan proposerClan, ModOptions options);
}

/// <inheritdoc cref="IOfflineFactionProtection"/>
public class OfflineFactionProtection : IOfflineFactionProtection
{
    private readonly IPlayerManager playerManager;
    private readonly IObjectManager objectManager;

    public OfflineFactionProtection(IPlayerManager playerManager, IObjectManager objectManager)
    {
        if (playerManager == null) throw new ArgumentNullException(nameof(playerManager));
        if (objectManager == null) throw new ArgumentNullException(nameof(objectManager));

        this.playerManager = playerManager;
        this.objectManager = objectManager;
    }

    public IFaction FindProtectedFaction(KingdomDecision decision, Clan proposerClan, ModOptions options)
    {
        bool blockDiplomacy = options.BlockAiDiplomacyOnOfflinePlayers;
        if (!blockDiplomacy && !options.BlockAiWarDeclarationsOnOfflinePlayers) return null;
        if (decision == null || proposerClan == null) return null;

        // A player makes a decision only while connected, so an offline player clan's proposal counts as AI.
        List<Clan> connectedClans = GetConnectedPlayerClans();
        if (connectedClans.Contains(proposerClan)) return null;

        AffectedFactions affected = GetAffectedFactions(decision);
        IFaction protectedFaction = FindOfflinePlayerFaction(affected.PulledIntoWar, connectedClans);
        if (protectedFaction != null) return protectedFaction;
        if (!blockDiplomacy) return null;

        return FindOfflinePlayerFaction(affected.StanceChanged, connectedClans);
    }

    // PulledIntoWar: a faction another kingdom's choice puts at war, such as a war target or a called kingdom; both
    // options protect it. StanceChanged: any other faction whose diplomacy changes; only the diplomacy option protects it.
    private readonly record struct AffectedFactions(IFaction[] PulledIntoWar, IFaction[] StanceChanged);

    private static readonly IFaction[] None = Array.Empty<IFaction>();

    private static AffectedFactions GetAffectedFactions(KingdomDecision decision) => decision switch
    {
        DeclareWarDecision declareWar => new(
            PulledIntoWar: new[] { declareWar.FactionToDeclareWarOn },
            StanceChanged: new IFaction[] { decision.Kingdom }),
        ProposeCallToWarAgreementDecision proposeCallToWar => new(
            PulledIntoWar: new IFaction[] { proposeCallToWar.KingdomToCallToWarAgainst, proposeCallToWar.CalledKingdom },
            StanceChanged: new IFaction[] { decision.Kingdom }),
        // The deciding kingdom is the called kingdom here, so accepting pulls it into the war.
        AcceptCallToWarAgreementDecision acceptCallToWar => new(
            PulledIntoWar: new IFaction[] { acceptCallToWar.KingdomToCallToWarAgainst, decision.Kingdom },
            StanceChanged: new IFaction[] { acceptCallToWar.CallingKingdom }),
        MakePeaceKingdomDecision makePeace => new(
            PulledIntoWar: None,
            StanceChanged: new[] { makePeace.FactionToMakePeaceWith, decision.Kingdom }),
        StartAllianceDecision startAlliance => new(
            PulledIntoWar: None,
            StanceChanged: new IFaction[] { startAlliance.KingdomToStartAllianceWith, decision.Kingdom }),
        TradeAgreementDecision tradeAgreement => new(
            PulledIntoWar: None,
            StanceChanged: new IFaction[] { tradeAgreement.TargetKingdom, decision.Kingdom }),
        _ => new(PulledIntoWar: None, StanceChanged: None),
    };

    private IFaction FindOfflinePlayerFaction(IFaction[] factions, List<Clan> connectedClans)
    {
        foreach (IFaction faction in factions)
        {
            if (IsPlayerRuled(faction) && !HasConnectedPlayer(faction, connectedClans)) return faction;
        }

        return null;
    }

    // Only the ruling clan counts, so an offline player serving in an AI kingdom is not protected.
    private bool IsPlayerRuled(IFaction faction)
    {
        if (faction == null || faction.IsEliminated) return false;

        Clan rulingClan = faction switch
        {
            Kingdom kingdom => kingdom.RulingClan,
            Clan clan when clan.Kingdom == null => clan,
            _ => null,
        };

        return rulingClan != null && playerManager.Contains(rulingClan);
    }

    // Any connected player of the faction can respond, including a vassal or a coop clan member.
    // A mercenary does not count, it has no vote on the kingdom's diplomacy.
    private static bool HasConnectedPlayer(IFaction faction, List<Clan> connectedClans)
    {
        foreach (Clan clan in connectedClans)
        {
            if (clan == faction || (clan.Kingdom == faction && !clan.IsUnderMercenaryService)) return true;
        }

        return false;
    }

    private List<Clan> GetConnectedPlayerClans()
    {
        var clans = new List<Clan>();
        foreach (Player player in playerManager.Players)
        {
            if (!playerManager.IsConnected(player)) continue;

            Clan clan = GetCurrentClan(player);
            if (clan != null) clans.Add(clan);
        }

        return clans;
    }

    // Player.ClanId can lag a coop clan join until the next reconnect or save, so the hero's clan comes first.
    private Clan GetCurrentClan(Player player)
    {
        if (objectManager.TryGetObject(player.HeroId, out Hero hero) && hero.Clan != null) return hero.Clan;

        return objectManager.TryGetObject(player.ClanId, out Clan clan) ? clan : null;
    }
}
