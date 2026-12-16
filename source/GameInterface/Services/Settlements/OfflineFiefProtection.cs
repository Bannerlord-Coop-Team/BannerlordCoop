using Common;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Settlements;

/// <summary>
/// Decides whether the server keeps an AI party from picking a player fief as a new siege or raid target while its
/// owner's side has no player online.
/// </summary>
public interface IOfflineFiefProtection
{
    /// <summary>
    /// True when <see cref="ModOptions.BlockAiAttacksOnOfflinePlayerFiefs"/> is on, <paramref name="missionType"/> is a
    /// siege or a raid that <paramref name="party"/> isn't already carrying out at <paramref name="settlement"/>, a
    /// player clan owns the settlement, and no player of the owner's kingdom is online, or of the owner clan when it has
    /// no kingdom.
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
        if (owner == null || owner.IsEliminated || !playerManager.Contains(owner)) return false;

        if (owner.Kingdom == null) return !playerManager.HasConnectedPlayer(clan => clan == owner);

        // Any member of the owner's kingdom counts, a mercenary included, since it can defend the fief.
        return !playerManager.HasConnectedPlayer(clan => clan.Kingdom == owner.Kingdom);
    }
}
