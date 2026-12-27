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

    /// <summary>The start request whose accept came after the client stopped waiting. Only its simulation ends, and the
    /// player stays in the battle. Null when the player stops the simulation they watch.</summary>
    [ProtoMember(2)]
    public readonly string LateStartRequestId;

    public NetworkCancelBattleSimulation(string mapEventId, string lateStartRequestId = null)
    {
        MapEventId = mapEventId;
        LateStartRequestId = lateStartRequestId;
    }
}