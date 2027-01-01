using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>A diplomatic change removed a player party from a battle that is still running.</summary>
internal readonly struct PartyLeftBattleByDiplomacy : IEvent
{
    public readonly MapEvent Battle;
    public readonly PartyBase Party;

    public PartyLeftBattleByDiplomacy(MapEvent battle, PartyBase party)
    {
        Battle = battle;
        Party = party;
    }
}
