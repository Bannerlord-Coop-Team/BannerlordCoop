using ProtoBuf;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>One character and the number selected for a hideout raid or siege keep battle.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct TroopSelectionEntry
{
    [ProtoMember(1)] public string CharacterId { get; }
    [ProtoMember(2)] public int Count { get; }

    public TroopSelectionEntry(string characterId, int count)
    {
        CharacterId = characterId;
        Count = count;
    }
}
