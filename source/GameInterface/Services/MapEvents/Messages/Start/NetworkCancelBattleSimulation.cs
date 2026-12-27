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

    /// <summary>The client stopped waiting for its start to be accepted. Only the simulation ends then, and the player stays
    /// in the battle. False when the player stops the simulation they watch.</summary>
    [ProtoMember(2)]
    public readonly bool StartTimedOut;

    public NetworkCancelBattleSimulation(string mapEventId, bool startTimedOut = false)
    {
        MapEventId = mapEventId;
        StartTimedOut = startTimedOut;
    }
}