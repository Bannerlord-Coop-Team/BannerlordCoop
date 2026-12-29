using Common;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Settlements;

/// <summary>
/// Pauses new AI sieges and raids by and against a player side with no player online, so offline players come back
/// to the map as they left it.
/// </summary>
public interface IOfflineSiegeAndRaidProtection
{
    /// <summary>
    /// True when <paramref name="party"/> would start a siege or raid at <paramref name="settlement"/> while the
    /// settlement's owner or the party's clan is on an offline player side.
    /// </summary>
    bool ShouldBlock(Settlement settlement, MobileParty party, Army.ArmyTypes missionType);
}

/// <inheritdoc cref="IOfflineSiegeAndRaidProtection"/>
public class OfflineSiegeAndRaidProtection : IOfflineSiegeAndRaidProtection
{
    private readonly IPlayerManager playerManager;
    private readonly IModConfig modConfig;

    public OfflineSiegeAndRaidProtection(IPlayerManager playerManager, IModConfig modConfig)
    {
        this.playerManager = playerManager;
        this.modConfig = modConfig;
    }

    public bool ShouldBlock(Settlement settlement, MobileParty party, Army.ArmyTypes missionType)
    {
        if (ModInformation.IsClient || modConfig.Data.ModOptions?.BlockAiSiegesAndRaidsForOfflinePlayers != true) return false;
        if (missionType != Army.ArmyTypes.Besieger && missionType != Army.ArmyTypes.Raider) return false;

        // An attack under way when the last player logs off isn't torn down.
        bool alreadyAttackingIt = party.BesiegedSettlement == settlement || party.MapEvent?.MapEventSettlement == settlement;
        if (alreadyAttackingIt) return false;

        // A village's owner is its bound town's owner.
        return IsOfflinePlayerSide(settlement.OwnerClan) || IsOfflinePlayerSide(party.ActualClan);
    }

    // No kingdom: a player clan with no member online.
    // In a kingdom: a player clan, or any clan of a player-ruled kingdom, with no player of that kingdom online.
    private bool IsOfflinePlayerSide(Clan clan)
    {
        if (clan == null || clan.IsEliminated) return false;

        Kingdom kingdom = clan.Kingdom;
        if (kingdom == null)
            return playerManager.Contains(clan) && !playerManager.HasConnectedPlayer(member => member == clan);

        bool isPlayerSide = playerManager.Contains(clan) || playerManager.Contains(kingdom.RulingClan);
        if (!isPlayerSide) return false;

        // Any member of the kingdom counts, a mercenary included, since it can act for the kingdom.
        return !playerManager.HasConnectedPlayer(member => member.Kingdom == kingdom);
    }
}
