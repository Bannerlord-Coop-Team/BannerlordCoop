using Common.Logging;
using Serilog;
using System;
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
    /// Each skipped addon file and why. An addon in <see cref="Names"/> has an entry here for each part of it that was skipped.
    /// </summary>
    IReadOnlyList<SkippedAddon> Skipped { get; }

    /// <summary>Adds an addon, or a part of it such as its patches, that failed to <see cref="Skipped"/>, once per reason.</summary>
    void AddSkipped(Assembly addon, string reason);

    /// <summary>
    /// Logs <paramref name="exception"/> and adds the addon to <see cref="Skipped"/> as "<paramref name="action"/> threw"
    /// with the exception's message, for example <c>creating MyMod.PingHandler threw ...</c>.
    /// </summary>
    void AddFailure(Assembly addon, string action, Exception exception);
}

/// <inheritdoc cref="ILoadedCoopAddons"/>
public class LoadedCoopAddons : ILoadedCoopAddons
{
    private static readonly ILogger Logger = LogManager.GetLogger<LoadedCoopAddons>();

    private readonly List<string> names = new List<string>();
    private readonly List<SkippedAddon> skipped;

    /// <param name="skipped">What the addon loader skipped.</param>
    public LoadedCoopAddons(IEnumerable<SkippedAddon> skipped)
    {
        this.skipped = skipped.ToList();
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names => names;

    /// <inheritdoc/>
    public IReadOnlyList<SkippedAddon> Skipped => skipped;

    /// <summary>Adds an addon whose types were registered to <see cref="Names"/>.</summary>
    public void AddRegistered(Assembly addon) => names.Add($"{addon.GetName().Name} {addon.GetName().Version}");

    /// <inheritdoc/>
    public void AddSkipped(Assembly addon, string reason)
    {
        // Every join runs the registries again, so a failing one reports the same reason each time.
        var skip = new SkippedAddon(Path.GetFileName(addon.Location), reason);
        if (!skipped.Contains(skip)) skipped.Add(skip);
    }

    /// <inheritdoc/>
    public void AddFailure(Assembly addon, string action, Exception exception) => AddSkipped(addon, LogFailure(addon, action, exception));

    /// <summary>Logs <paramref name="exception"/> and returns the reason <see cref="AddFailure"/> adds.</summary>
    public static string LogFailure(Assembly addon, string action, Exception exception)
    {
        Logger.Error(exception, "Coop addon {Assembly} failed, {Action} threw", addon.GetName().Name, action);
        return $"{action} threw {exception.GetBaseException().Message}";
    }
}
