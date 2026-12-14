using System.Collections.Generic;

namespace GameInterface.Services.Addons;

/// <summary>
/// The coop addons this session registered, so crash reports name the mods involved, and the ones it skipped, for
/// <c>coop.addons.list</c>.
/// </summary>
public interface ILoadedCoopAddons
{
    /// <summary>Each addon's assembly name and version, for example <c>MyMod.CoopAddon 1.0.0.0</c>.</summary>
    IReadOnlyList<string> Names { get; }

    /// <summary>Each skipped addon file and why, for example <c>OldMod.CoopAddon.dll</c> and <c>it's for OldMod, which isn't active</c>.</summary>
    IReadOnlyList<(string File, string Reason)> Skipped { get; }
}

/// <inheritdoc cref="ILoadedCoopAddons"/>
public class LoadedCoopAddons : ILoadedCoopAddons
{
    public LoadedCoopAddons(IReadOnlyList<string> names, IReadOnlyList<(string File, string Reason)> skipped)
    {
        Names = names;
        Skipped = skipped;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names { get; }

    /// <inheritdoc/>
    public IReadOnlyList<(string File, string Reason)> Skipped { get; }
}
