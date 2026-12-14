using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEventParties.Messages;

/// <summary>
/// Client → server: one of the sender's troops scored a hit; apply it to the authoritative
/// <c>MapEventParty</c>. The attacker is keyed by character because battle setup can replace its spawn-time
/// descriptor before the server applies the hit.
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

    public NetworkTroopScoreHit(string mapEventPartyId, string attackingTroopId, string attackedTroopId, int damage, bool isFatal, bool isSimulatedHit, WeaponComponentData attackerWeapon, string captainId)
    {
        MapEventPartyId = mapEventPartyId;
        AttackingTroopId = attackingTroopId;
        AttackedTroopId = attackedTroopId;
        Damage = damage;
        IsFatal = isFatal;
        IsSimulatedHit = isSimulatedHit;
        AttackerWeapon = attackerWeapon;
        CaptainId = captainId;
    }
}
