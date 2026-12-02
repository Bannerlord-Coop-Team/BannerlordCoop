namespace CoopCompatScan;

/// <summary>One DLL from a module's client or server bin folder.</summary>
internal sealed record ModuleAssembly(string Bin, string Name, string? Sha256, AssemblyKind Kind, string? Error);

/// <summary>What a module declares, the DLLs its bin folders hold and the declared DLLs no bin folder has.</summary>
internal sealed record ModuleInventory(SubModuleXml Module, IReadOnlyList<ModuleAssembly> Assemblies, IReadOnlyList<string> MissingDlls);

/// <summary>Lists what a module declares and ships, so a scan knows which DLLs it can analyse.</summary>
internal interface IModuleInventoryReader
{
    ModuleInventory Read(string folder);
}

/// <inheritdoc cref="IModuleInventoryReader"/>
internal sealed class ModuleInventoryReader : IModuleInventoryReader
{
    private readonly IModuleBins bins;
    private readonly IAssemblyReader assemblies;

    public ModuleInventoryReader(IModuleBins bins, IAssemblyReader assemblies)
    {
        this.bins = bins;
        this.assemblies = assemblies;
    }

    public ModuleInventory Read(string folder)
    {
        var module = SubModuleXml.Read(Path.Combine(folder, "SubModule.xml"));
        var found = new List<ModuleAssembly>();
        // Listing a DLL resolves none of its references, so the resolver gets no search folders.
        using var resolver = new ScanResolver(assemblies);
        foreach (var bin in bins.ExistingBins(folder))
        {
            foreach (var path in bins.Dlls(bin))
            {
                using var snapshot = assemblies.Read(path, resolver.Parameters);
                found.Add(new ModuleAssembly(Path.GetFileName(bin), Path.GetFileName(path), snapshot.Sha256, snapshot.Kind, snapshot.Error));
            }
        }

        var present = found.Select(assembly => assembly.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = module.DeclaredDlls.Where(name => !present.Contains(name)).ToArray();
        return new ModuleInventory(module, found, missing);
    }
}
