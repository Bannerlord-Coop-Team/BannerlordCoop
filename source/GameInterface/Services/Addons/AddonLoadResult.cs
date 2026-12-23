using Coop.Api;
using System.Collections.Generic;

namespace GameInterface.Services.Addons;

/// <summary>The coop addons <see cref="ICoopAddonLoader"/> created, in module load order, and what it skipped.</summary>
public sealed record AddonLoadResult(IReadOnlyList<CoopAddon> Addons, IReadOnlyList<SkippedAddon> Skipped);

/// <summary>
/// An addon file co-op skipped, or part of one, and why, for example <c>OldMod.CoopAddon.dll</c> and
/// <c>it's for OldMod, which isn't active</c>. A bin folder that can't be searched is listed the same way.
/// </summary>
public sealed record SkippedAddon(string File, string Reason);
