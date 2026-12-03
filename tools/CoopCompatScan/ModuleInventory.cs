namespace CoopCompatScan;

/// <summary>One DLL from a module's client or server bin folder.</summary>
internal sealed record ModuleAssembly(string Bin, string Name, string? Sha256, AssemblyKind Kind, string? Error);

/// <summary>What a module declares, the DLLs its bin folders hold and the declared DLLs no bin folder has.</summary>
internal sealed record ModuleInventory(SubModuleXml Module, IReadOnlyList<ModuleAssembly> Assemblies, IReadOnlyList<string> MissingDlls);
