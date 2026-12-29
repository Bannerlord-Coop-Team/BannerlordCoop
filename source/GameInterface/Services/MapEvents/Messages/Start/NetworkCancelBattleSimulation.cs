using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Start;

/// <summary>
/// Request cancellation of an unfinished battle simulation.
/// The server accepts this only from the client currently doing the simulation
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkCancelBattleSimulation : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    // A timed-out start releases only this request. A normal scoreboard retreat has no request id.
    [ProtoMember(2)]
    public readonly string TimedOutStartRequestId;

    public NetworkCancelBattleSimulation(string mapEventId, string timedOutStartRequestId = null)
    {
        MapEventId = mapEventId;
        TimedOutStartRequestId = timedOutStartRequestId;
    }
}