namespace GameInterface.Services.MapEvents.Extensions;

/// <summary>Reads the current host epoch for battle state messages.</summary>
public static class BattleHostRegistryExtensions
{
    /// <summary>The battle's current host epoch, or 0 (unstamped) when it has no host assignment.</summary>
    public static int CurrentEpochOrZero(this IBattleHostRegistry registry, string mapEventId) =>
        registry.TryGet(mapEventId, out var assignment) ? assignment.Epoch : 0;
}
