namespace GameInterface.Services.Locations;

/// <summary>Shares the current location fight between the mission and this client's campaign patches.</summary>
public interface ILocationFightRegistry
{
    ILocationFight Current { get; set; }
}

/// <inheritdoc cref="ILocationFightRegistry"/>
internal sealed class LocationFightRegistry : ILocationFightRegistry
{
    public ILocationFight Current { get; set; }
}
