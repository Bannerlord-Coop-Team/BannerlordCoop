using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// The coop addons this session registered, so crash reports name the mods involved, and what it skipped, for
/// <c>coop.addons.list</c>.
/// </summary>
public interface ILoadedCoopAddons
{
    /// <summary>Each addon's assembly name and version, for example <c>MyMod.CoopAddon 1.0.0.0</c>.</summary>
    IReadOnlyList<string> Names { get; }

    /// <summary>
    /// Each skipped addon file and why, for example <c>OldMod.CoopAddon.dll</c> and <c>it's for OldMod, which isn't active</c>.
    /// An addon in <see cref="Names"/> has an entry here for each part of it that was skipped.
    /// </summary>
    IReadOnlyList<(string File, string Reason)> Skipped { get; }

    /// <summary>Adds an addon, or a part of it such as its patches, that failed to <see cref="Skipped"/>, once per reason.</summary>
    void AddSkipped(Assembly addon, string reason);
}

/// <inheritdoc cref="ILoadedCoopAddons"/>
public class LoadedCoopAddons : ILoadedCoopAddons
{
    private readonly List<string> names = new List<string>();
    private readonly List<(string File, string Reason)> skipped;

    /// <param name="skipped">What the addon loader skipped.</param>
    public LoadedCoopAddons(IEnumerable<(string File, string Reason)> skipped)
    {
        this.skipped = skipped.ToList();
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names => names;

    /// <inheritdoc/>
    public IReadOnlyList<(string File, string Reason)> Skipped => skipped;

    /// <summary>Adds an addon whose types were registered to <see cref="Names"/>.</summary>
    public void AddRegistered(Assembly addon) => names.Add($"{addon.GetName().Name} {addon.GetName().Version}");

    /// <inheritdoc/>
    public void AddSkipped(Assembly addon, string reason)
    {
        // Every join runs the registries again, so a failing one reports the same reason each time.
        var skip = (Path.GetFileName(addon.Location), reason);
        if (!skipped.Contains(skip)) skipped.Add(skip);
    }
}
