namespace CoopCompatScan;

/// <summary>A method in a Coop DLL the scan left open: a patch site without a settled target, or a body it couldn't decode.</summary>
internal sealed record OpenMethod(string Bin, string Dll, string Method);

/// <summary>The methods Coop's Harmony patches target, with what the scan couldn't settle.</summary>
internal sealed record CoopCatalogue(string Version, IReadOnlyList<string> Targets, IReadOnlyList<OpenMethod> UnresolvedPatches,
    IReadOnlyList<OpenMethod> UnreadableBodies, IReadOnlyList<ModuleAssembly> UnreadableDlls);
