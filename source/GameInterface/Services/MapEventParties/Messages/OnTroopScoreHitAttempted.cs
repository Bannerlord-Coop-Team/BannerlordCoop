using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEventParties.Messages;

/// <summary>
/// A hit scored by one of <see cref="MapEventParty"/>'s troops that the server must account (roster xp,
/// hero combat-hit event and <c>ContributionToBattle</c>). Published on the client that applied the blow:
/// by the <c>MapEventParty.OnTroopScoreHit</c> prefix for native missions, and by <c>CoopAgentOrigin</c>
/// for live coop battles, where the native supplier chain never reaches the map event party.
/// </summary>
public readonly struct OnTroopScoreHitAttempted : IEvent
{
    public readonly MapEventParty MapEventParty;
    public readonly CharacterObject AttackingTroop;
    public readonly CharacterObject AttackedTroop;
    public readonly int Damage;
    public readonly bool IsFatal;
    public readonly bool IsSimulatedHit;
    public readonly WeaponComponentData AttackerWeapon;
    // The attacker's formation captain, null when it has none. Feeds the captain perk bonus of the xp model.
    public readonly CharacterObject Captain;
    public readonly int AttackerTroopSeed;

    public OnTroopScoreHitAttempted(MapEventParty mapEventParty, CharacterObject attackingTroop, CharacterObject attackedTroop, int damage, bool isFatal, bool isSimulatedHit, WeaponComponentData attackerWeapon, CharacterObject captain, int attackerTroopSeed = 0)
    {
        MapEventParty = mapEventParty;
        AttackingTroop = attackingTroop;
        AttackedTroop = attackedTroop;
        Damage = damage;
        IsFatal = isFatal;
        IsSimulatedHit = isSimulatedHit;
        AttackerWeapon = attackerWeapon;
        Captain = captain;
        AttackerTroopSeed = attackerTroopSeed;
    }
}
