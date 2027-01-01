using ProtoBuf;
using TaleWorlds.Core;

namespace Missions.Data;

[ProtoContract(SkipConstructor = true)]
public class MissionWeaponData
{
    [ProtoMember(1)]
    public readonly string ItemObjectId;

    [ProtoMember(2)]
    public readonly string ItemModifierId;

    [ProtoMember(3)]
    public readonly Banner Banner;

    [ProtoMember(4)]
    public readonly short DataValue;

    [ProtoMember(5)]
    public readonly short ReloadPhase;

    // Tag 6 was AmmoWeaponData. Leave it unused.

    public MissionWeaponData(
        string itemObjectId,
        string itemModifierId,
        Banner banner,
        short dataValue,
        short reloadPhase)
    {
        ItemObjectId = itemObjectId;
        ItemModifierId = itemModifierId;
        Banner = banner;
        DataValue = dataValue;
        ReloadPhase = reloadPhase;
    }
}
