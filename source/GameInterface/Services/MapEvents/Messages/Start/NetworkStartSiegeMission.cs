using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Start;

/// <summary>
/// Opens a walls-assault, keep or siege-ambush mission on an authoritative participant. Carries the server's siege inputs,
/// rebuilt on each new mission claim and shared by every entrant of that mission so they load the same scene.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal record NetworkStartSiegeMission : ICommand
{
    [ProtoMember(1)]
    public string MapEventId { get; }
    [ProtoMember(2)]
    public int WallLevel { get; }
    [ProtoMember(3)]
    public float[] WallHitPointRatios { get; }
    [ProtoMember(4)]
    public SiegeEngineState[] AttackerEngines { get; }
    [ProtoMember(5)]
    public SiegeEngineState[] DefenderEngines { get; }
    // ProtoMember 6 previously carried the initiator and is reserved.
    [ProtoMember(7)]
    public bool IsSallyOut { get; }
    [ProtoMember(8)]
    public string SettlementId { get; }
    /// <summary>The keep (lord's hall) battle after the walls, instead of the walls themselves.</summary>
    [ProtoMember(9)]
    public bool IsLordsHall { get; }

    /// <summary>The party whose explicit start request allows it to enter while wounded.</summary>
    [ProtoMember(10)]
    public string WoundedEntryPartyId { get; init; }

    /// <summary>The server already has an open mission for this assault.</summary>
    [ProtoMember(11)]
    public bool IsLateJoin { get; init; }

    public NetworkStartSiegeMission(string mapEventId, int wallLevel, float[] wallHitPointRatios,
        SiegeEngineState[] attackerEngines, SiegeEngineState[] defenderEngines, string settlementId,
        string woundedEntryPartyId, bool isSallyOut = false, bool isLordsHall = false, bool isLateJoin = false)
    {
        MapEventId = mapEventId;
        WallLevel = wallLevel;
        WallHitPointRatios = wallHitPointRatios;
        AttackerEngines = attackerEngines;
        DefenderEngines = defenderEngines;
        SettlementId = settlementId;
        IsSallyOut = isSallyOut;
        IsLordsHall = isLordsHall;
        IsLateJoin = isLateJoin;
        WoundedEntryPartyId = woundedEntryPartyId;
    }
}

/// <summary>
/// One deployed siege engine as the mission reads it: type, position in the compact deployed-engine snapshot,
/// and remaining health.
/// Public because the mission host (Missions assembly) also reports final engine states with it.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public record SiegeEngineState
{
    [ProtoMember(1)]
    public string EngineTypeId { get; }
    [ProtoMember(2)]
    public int Index { get; }
    [ProtoMember(3)]
    public float Health { get; }
    [ProtoMember(4)]
    public float MaxHealth { get; }

    public SiegeEngineState(string engineTypeId, int index, float health, float maxHealth)
    {
        EngineTypeId = engineTypeId;
        Index = index;
        Health = health;
        MaxHealth = maxHealth;
    }
}
