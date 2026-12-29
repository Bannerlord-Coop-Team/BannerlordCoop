using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.BloodFeuds.Data;

/// <summary>
/// The clans that currently hold at least one player hero, grouped once per listener and passed to the blood feud services
/// </summary>
public sealed class BloodFeudPlayerClans
{
    private readonly Dictionary<Clan, BloodFeudPlayerClan> playerClans;

    public BloodFeudPlayerClans(Dictionary<Clan, BloodFeudPlayerClan> playerClans)
    {
        this.playerClans = playerClans;
    }

    public IEnumerable<BloodFeudPlayerClan> All => playerClans.Values;

    public bool TryGet(Clan clan, out BloodFeudPlayerClan playerClan)
    {
        playerClan = null;
        return clan != null && playerClans.TryGetValue(clan, out playerClan);
    }
}
