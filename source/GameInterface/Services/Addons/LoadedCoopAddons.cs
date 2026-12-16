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

    /// <summary>Adds a part of a registered addon that failed, such as its patches, to <see cref="Skipped"/>.</summary>
    void AddSkipped(Assembly addon, string reason);
}

/// <inheritdoc cref="ILoadedCoopAddons"/>
public class LoadedCoopAddons : ILoadedCoopAddons
{
    private readonly List<(string File, string Reason)> skipped;

    public LoadedCoopAddons(IReadOnlyList<string> names, IEnumerable<(string File, string Reason)> skipped)
    {
        Names = names;
        this.skipped = skipped.ToList();
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names { get; }

    /// <inheritdoc/>
    public IReadOnlyList<(string File, string Reason)> Skipped => skipped;

    /// <inheritdoc/>
    public void AddSkipped(Assembly addon, string reason) => skipped.Add((Path.GetFileName(addon.Location), reason));
}
