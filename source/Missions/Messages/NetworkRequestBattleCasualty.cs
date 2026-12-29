using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// Owner → server (over the campaign network): one of the owner's battle agents became a casualty, so the
/// server applies it to the authoritative map-event roster and fans it out to clients via the existing
/// MapEventParty casualty sync. The host's own mission accounting is suppressed during a coop battle, so
/// this is the single source of battle casualties.
/// The character is a fallback if battle setup replaced the spawn descriptor.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRequestBattleCasualty : IEvent
{
    [ProtoMember(1)]
    public readonly string MapEventPartyId;
    /// <summary>Object-manager id of the troop's <see cref="TaleWorlds.CampaignSystem.CharacterObject"/>.</summary>
    [ProtoMember(2)]
    public readonly string TroopCharacterId;
    /// <summary>True if the troop was wounded (fell unconscious) rather than killed outright.</summary>
    [ProtoMember(3)]
    public readonly bool Wounded;
    [ProtoMember(4)]
    public readonly int TroopSeed;

    public NetworkRequestBattleCasualty(string mapEventPartyId, string troopCharacterId, bool wounded, int troopSeed = 0)
    {
        MapEventPartyId = mapEventPartyId;
        TroopCharacterId = troopCharacterId;
        Wounded = wounded;
        TroopSeed = troopSeed;
    }
}
