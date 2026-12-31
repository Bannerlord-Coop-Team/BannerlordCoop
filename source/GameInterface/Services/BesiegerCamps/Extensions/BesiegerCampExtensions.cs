using GameInterface.Services.PartyBases.Extensions;
using System.Linq;
using TaleWorlds.CampaignSystem.Siege;

namespace GameInterface.Services.BesiegerCamps.Extensions;

public static class BesiegerCampExtensions
{
    public static bool HasPlayer(this BesiegerCamp camp) =>
        camp.GetInvolvedPartiesForEventType().Any(party => party.IsPlayerParty());
}
