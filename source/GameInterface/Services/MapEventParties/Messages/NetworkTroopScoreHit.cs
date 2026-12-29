using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEventParties.Messages;

/// <summary>
/// Client → server: one of the sender's troops scored a hit; apply it to the authoritative
/// <c>MapEventParty</c>. The character is a fallback if battle setup replaced the spawn descriptor.
/// </summary>
[ProtoContract]
public readonly struct NetworkTroopScoreHit : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventPartyId;
    [ProtoMember(2)]
    public readonly string AttackingTroopId;
    [ProtoMember(3)]
    public readonly string AttackedTroopId;
    [ProtoMember(4)]
    public readonly int Damage;
    [ProtoMember(5)]
    public readonly bool IsFatal;
    [ProtoMember(6)]
    public readonly bool IsSimulatedHit;
    [ProtoMember(7)]
    public readonly WeaponComponentData AttackerWeapon;
    // Null when the attacker's formation has no captain.
    [ProtoMember(8)]
    public readonly string CaptainId;
    [ProtoMember(9)]
    public readonly int AttackerTroopSeed;

    public NetworkTroopScoreHit(string mapEventPartyId, string attackingTroopId, string attackedTroopId, int damage, bool isFatal, bool isSimulatedHit, WeaponComponentData attackerWeapon, string captainId, int attackerTroopSeed = 0)
    {
        MapEventPartyId = mapEventPartyId;
        AttackingTroopId = attackingTroopId;
        AttackedTroopId = attackedTroopId;
        Damage = damage;
        IsFatal = isFatal;
        IsSimulatedHit = isSimulatedHit;
        AttackerWeapon = attackerWeapon;
        CaptainId = captainId;
        AttackerTroopSeed = attackerTroopSeed;
    }
}
