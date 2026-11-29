using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Services.Players.Data;

/// <summary>Stores a player's controller identity, campaign objects and last known platform name.</summary>
[ProtoContract(SkipConstructor = true)]
public class Player
{
    [ProtoMember(1)]
    public readonly string ControllerId;
    [ProtoMember(2)]
    public readonly string HeroId;
    [ProtoMember(3)]
    public readonly string MobilePartyId;
    [ProtoMember(4)]
    public readonly string ClanId;
    [ProtoMember(5)]
    public readonly string CharacterObjectId;
    [ProtoMember(6)]
    public string PlatformName { get; set; }
    [ProtoMember(7)]
    public readonly string OriginalClanId;

    private Dictionary<string, float> crimeRatings;

    [ProtoMember(8)]
    public Dictionary<string, float> CrimeRatings
    {
        get => crimeRatings ?? (crimeRatings = new Dictionary<string, float>());
        set => crimeRatings = value;
    }

    private List<string> mapTrackedControllerIds;

    [ProtoMember(9)]
    public List<string> MapTrackedControllerIds
    {
        get => mapTrackedControllerIds ??= new List<string>();
        set => mapTrackedControllerIds = value;
    }

    // Associates one controller with its registered campaign objects.
    public Player(string controllerId, string heroId, string mobilePartyId, string clanId, string characterObjectId, string originalClanId = null)
    {
        ControllerId = controllerId;
        HeroId = heroId;
        MobilePartyId = mobilePartyId;
        ClanId = clanId;
        CharacterObjectId = characterObjectId;
        OriginalClanId = originalClanId ?? clanId;
    }

    public void CopyMetadataFrom(Player source, bool includeCrimeRatings = true)
    {
        PlatformName = source.PlatformName;
        MapTrackedControllerIds = source.MapTrackedControllerIds;
        if (includeCrimeRatings)
            CrimeRatings = source.CrimeRatings;
    }
}
