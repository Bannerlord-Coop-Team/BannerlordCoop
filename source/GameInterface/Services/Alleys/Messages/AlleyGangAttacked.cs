using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Alleys.Messages;

/// <summary>The server accepted an attack that cleared or took over a gang's alley.</summary>
internal readonly struct AlleyGangAttacked : IEvent
{
    public readonly Hero Player;
    public readonly Hero GangLeader;

    public AlleyGangAttacked(Hero player, Hero gangLeader)
    {
        Player = player;
        GangLeader = gangLeader;
    }
}
