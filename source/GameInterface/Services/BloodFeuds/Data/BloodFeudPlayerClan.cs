using GameInterface.Services.Players.Data;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.BloodFeuds.Data;

/// <summary>
/// A clan that currently holds at least one player hero, with those players
/// </summary>
public sealed class BloodFeudPlayerClan
{
    public Clan Clan { get; }
    public string ClanId { get; }
    public List<Player> Players { get; } = new();

    public BloodFeudPlayerClan(Clan clan, string clanId)
    {
        Clan = clan;
        ClanId = clanId;
    }
}
