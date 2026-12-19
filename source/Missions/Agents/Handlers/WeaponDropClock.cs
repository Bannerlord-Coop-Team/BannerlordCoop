using System;

namespace Missions.Agents.Handlers;

/// <summary>The wall clock <see cref="WeaponDropHandler"/> times its pending drops and requests by.</summary>
public interface IWeaponDropClock
{
    DateTime UtcNow { get; }
}

/// <inheritdoc cref="IWeaponDropClock"/>
public sealed class WeaponDropClock : IWeaponDropClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
