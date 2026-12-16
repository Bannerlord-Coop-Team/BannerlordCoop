using Common;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Settlements;

/// <summary>
/// Decides whether the server keeps an AI party from starting a siege or raid that involves a player side with no
/// player online, on either end, so offline players come back to the map as they left it.
/// </summary>
public interface IOfflineFiefProtection
{
    /// <summary>
    /// True when <see cref="ModOptions.BlockAiSiegesAndRaidsForOfflinePlayers"/> is on, <paramref name="missionType"/>
    /// is a siege or a raid that <paramref name="party"/> isn't already carrying out at <paramref name="settlement"/>,
    /// and the settlement's owner or the party's clan is on an offline player side.
    /// </summary>
    /// <remarks>
    /// A clan is on an offline player side when, in a kingdom, the clan is a player clan or a player rules the kingdom
    /// and no player of that kingdom is online, or, with no kingdom, the clan is a player clan with none of its players
    /// online.
    /// </remarks>
    bool ShouldBlock(Settlement settlement, MobileParty party, Army.ArmyTypes missionType);
}

/// <inheritdoc cref="IOfflineFiefProtection"/>
public class OfflineFiefProtection : IOfflineFiefProtection
{
    private readonly IPlayerManager playerManager;

    public OfflineFiefProtection(IPlayerManager playerManager)
    {
        this.playerManager = playerManager;
    }

    public bool ShouldBlock(Settlement settlement, MobileParty party, Army.ArmyTypes missionType)
    {
        if (ModInformation.IsClient || !ModConfigProvider.ModOptions.BlockAiSiegesAndRaidsForOfflinePlayers) return false;
        if (missionType != Army.ArmyTypes.Besieger && missionType != Army.ArmyTypes.Raider) return false;

        // An attack under way when the last player logs off isn't torn down.
        bool alreadyAttackingIt = party.BesiegedSettlement == settlement || party.MapEvent?.MapEventSettlement == settlement;
        if (alreadyAttackingIt) return false;

        // A village's owner is its bound town's owner.
        return IsOfflinePlayerSide(settlement.OwnerClan) || IsOfflinePlayerSide(party.ActualClan);
    }

    private bool IsOfflinePlayerSide(Clan clan)
    {
        if (clan == null || clan.IsEliminated) return false;

        Kingdom kingdom = clan.Kingdom;
        if (kingdom == null)
            return playerManager.Contains(clan) && !playerManager.HasConnectedPlayer(member => member == clan);

        // An AI lord counts too when a player rules the kingdom.
        if (!playerManager.Contains(clan) && !playerManager.Contains(kingdom.RulingClan)) return false;

        // Any member of the kingdom counts, a mercenary included, since it can act for the kingdom.
        return !playerManager.HasConnectedPlayer(member => member.Kingdom == kingdom);
    }
}
