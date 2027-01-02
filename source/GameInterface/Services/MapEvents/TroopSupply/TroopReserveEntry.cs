using ProtoBuf;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>
/// One troop the server has committed to a battle, in the authoritative spawn order. The server owns the
/// <see cref="Seed"/> that identifies the soldier for hits and casualties. If a roster rebuild replaces it,
/// the server falls back to <see cref="CharacterId"/>. <see cref="FormationClass"/> controls spawn prioritisation.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public struct TroopReserveEntry
{
    [ProtoMember(1)]
    public int Seed { get; }
    [ProtoMember(2)]
    public string CharacterId { get; }
    [ProtoMember(4)]
    public int FormationClass { get; }
    /// <summary>One-based side-wide mission supply order, or zero when ordinary apportionment applies.</summary>
    [ProtoMember(5)]
    public int SupplyOrder { get; }

    [ProtoMember(6)]
    public float? Health { get; }

    public TroopReserveEntry(int seed, string characterId, int formationClass, int supplyOrder = 0, float? health = null)
    {
        Seed = seed;
        CharacterId = characterId;
        FormationClass = formationClass;
        SupplyOrder = supplyOrder;
        Health = health;
    }
}
