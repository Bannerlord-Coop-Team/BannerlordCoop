using Common.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Start;

/// <summary>
/// [Server, local] An auto-resolve simulation claimed the map event and was set up. Published on the game thread in the
/// same action as the claim.
/// </summary>
public readonly struct BattleSimulationStarted : IEvent
{
    public readonly string MapEventId;

    public BattleSimulationStarted(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
