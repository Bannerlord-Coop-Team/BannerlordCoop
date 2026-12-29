using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.TroopSupply.Messages;

/// <summary>Only the identities of the troops left to field. This does not grant their reserve.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct ReturningParty
{
    [ProtoMember(1)] public readonly string PartyId;
    [ProtoMember(2)] public readonly int[] Seeds;

    public ReturningParty(string partyId, int[] seeds)
    {
        PartyId = partyId;
        Seeds = seeds;
    }
}

/// <summary>
/// The server tells participants which troops can still save a side. An empty update ends the wait.
/// A departure cancels even buffered troops and carries a zero deadline.
/// The host reports completion with the original deadline so a late reply cannot end a second return.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public sealed class NetworkBattleReturn : IEvent
{
    [ProtoMember(1)] public readonly string MapEventId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly BattleSideEnum Side;
    [ProtoMember(4)] public readonly long DeadlineUtcTicks;
    [ProtoMember(5)] public readonly ReturningParty[] Parties;

    public NetworkBattleReturn(string mapEventId, string controllerId, BattleSideEnum side, long deadlineUtcTicks,
        ReturningParty[] parties = null)
    {
        MapEventId = mapEventId;
        ControllerId = controllerId;
        Side = side;
        DeadlineUtcTicks = deadlineUtcTicks;
        Parties = parties;
    }
}
