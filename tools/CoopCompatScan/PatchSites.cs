namespace CoopCompatScan;

/// <summary>One place a DLL patches from. Source is the patch method, target provider or calling method, and Target the
/// patched method, both as DeclaringType::Name. Target is null when the scan couldn't settle it.</summary>
internal sealed record PatchSite(string Source, string? Target);

/// <summary>The patch sites found in a set of types, and the methods whose bodies couldn't be decoded.</summary>
internal sealed record PatchSites(IReadOnlyList<PatchSite> Sites, IReadOnlyList<string> UnreadableBodies);
