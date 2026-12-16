using Common;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Settlements;

/// <summary>
/// Decides whether the server keeps an AI party from picking a player's fief, or any fief of a player-ruled kingdom, as a
/// new siege or raid target while that side has no player online.
/// </summary>
public interface IOfflineFiefProtection
{
    /// <summary>
    /// True when <see cref="ModOptions.BlockAiAttacksOnOfflinePlayerFiefs"/> is on, <paramref name="missionType"/> is a
    /// siege or a raid that <paramref name="party"/> isn't already carrying out at <paramref name="settlement"/>, and
    /// the owner's side is offline: in a kingdom, a player clan owns the settlement or rules the kingdom and no player of
    /// that kingdom is online; with no kingdom, a player clan owns it and none of its players is online.
    /// </summary>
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
        if (ModInformation.IsClient || !ModConfigProvider.ModOptions.BlockAiAttacksOnOfflinePlayerFiefs) return false;
        if (missionType != Army.ArmyTypes.Besieger && missionType != Army.ArmyTypes.Raider) return false;

        // An attack under way when the last player logs off isn't torn down.
        bool alreadyAttackingIt = party.BesiegedSettlement == settlement || party.MapEvent?.MapEventSettlement == settlement;
        if (alreadyAttackingIt) return false;

        // A village's owner is its bound town's owner.
        Clan owner = settlement.OwnerClan;
        if (owner == null || owner.IsEliminated) return false;

        Kingdom kingdom = owner.Kingdom;
        if (kingdom == null)
            return playerManager.Contains(owner) && !playerManager.HasConnectedPlayer(clan => clan == owner);

        // An AI lord's fief counts too when a player rules the kingdom.
        if (!playerManager.Contains(owner) && !playerManager.Contains(kingdom.RulingClan)) return false;

        // Any member of the kingdom counts, a mercenary included, since it can defend the fief.
        return !playerManager.HasConnectedPlayer(clan => clan.Kingdom == kingdom);
    }
}
