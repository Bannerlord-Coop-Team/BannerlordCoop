using System.Collections.Generic;

namespace GameInterface.Services.Addons;

/// <summary>The coop addons this session registered, so crash reports name the mods involved.</summary>
public interface ILoadedCoopAddons
{
    /// <summary>Each addon's assembly name and version, for example <c>MyMod.CoopAddon 1.0.0.0</c>.</summary>
    IReadOnlyList<string> Names { get; }
}

/// <inheritdoc cref="ILoadedCoopAddons"/>
public class LoadedCoopAddons : ILoadedCoopAddons
{
    public LoadedCoopAddons(IReadOnlyList<string> names)
    {
        Names = names;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names { get; }
}
