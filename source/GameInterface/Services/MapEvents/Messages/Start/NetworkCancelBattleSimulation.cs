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

    /// <summary>The server's accept came after the client stopped waiting, so its player stays in the battle.</summary>
    [ProtoMember(2)]
    public readonly bool StartTimedOut;

    public NetworkCancelBattleSimulation(string mapEventId, bool startTimedOut = false)
    {
        MapEventId = mapEventId;
        StartTimedOut = startTimedOut;
    }
}