using Common.Messaging;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Party.Messages;

/// <summary>The party screen opened a garrison member or settlement prisoner roster.</summary>
internal readonly struct GarrisonRosterOpened : IEvent
{
    public readonly TroopRoster Roster;

    public GarrisonRosterOpened(TroopRoster roster)
    {
        Roster = roster;
    }
}
