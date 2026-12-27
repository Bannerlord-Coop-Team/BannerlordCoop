using Coop.Api.Messaging;
using ProtoBuf;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents.Messages.Start;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkStartAttackMission : ICommand
{
    [ProtoMember(1)]
    public readonly int RandomTerrainSeed;

    [ProtoMember(2)]
    public readonly string MapEventId;

    [ProtoMember(3)]
    public readonly AtmosphereInfo AtmosphereOnCampaign;

    /// <summary>The original mission initiator (the raid initiator for hideouts), kept for lifecycle logs. <see cref="WoundedEntryPartyId"/> controls wounded entry.</summary>
    [ProtoMember(4)]
    public readonly string InitiatingPartyId;

    [ProtoMember(5)]
    public readonly MissionInitializerRecord MissionInitializer;

    [ProtoMember(6)]
    public readonly bool IsHideout;

    [ProtoMember(7)]
    public readonly bool IsDirectAssault;

    /// <summary>The party allowed to enter while wounded: the requester, or the raid initiator for hideouts.</summary>
    [ProtoMember(8)]
    public readonly string WoundedEntryPartyId;

    /// <summary>The recipient's pending join for this start, sent back when no mission opens.</summary>
    [ProtoMember(9)]
    public Guid ReservationId { get; init; }

    public NetworkStartAttackMission(string mapEventId, MissionInitializerRecord missionInitializer,
        string initiatingPartyId, string woundedEntryPartyId, bool isHideout = false, bool isDirectAssault = false)
    {
        MapEventId = mapEventId;
        RandomTerrainSeed = missionInitializer.RandomTerrainSeed;
        AtmosphereOnCampaign = missionInitializer.AtmosphereOnCampaign;
        InitiatingPartyId = initiatingPartyId;
        MissionInitializer = missionInitializer;
        IsHideout = isHideout;
        IsDirectAssault = isDirectAssault;
        WoundedEntryPartyId = woundedEntryPartyId;
        ReservationId = default;
    }
}
