namespace CoopCompatScan;

/// <summary>A method in a Coop DLL the scan left open: a patch site without a settled target, or a body it couldn't decode.</summary>
internal sealed record OpenMethod(string Bin, string Dll, string Method);

/// <summary>The methods Coop's Harmony patches target, with what the scan couldn't settle.</summary>
internal sealed record CoopCatalogue(string Version, IReadOnlyList<string> Targets, IReadOnlyList<OpenMethod> UnresolvedPatches,
    IReadOnlyList<OpenMethod> UnreadableBodies, IReadOnlyList<ModuleAssembly> UnreadableDlls);

/// <summary>Builds the catalogue of Coop's patch targets from the DLLs of an installed Coop module.</summary>
internal interface ICoopCatalogueReader
{
    /// <summary>Reads every Coop DLL that references Harmony. The game install, when given, supplies the game's own types.</summary>
    CoopCatalogue Read(string coopFolder, string? gameFolder);
}

/// <inheritdoc cref="ICoopCatalogueReader"/>
internal sealed class CoopCatalogueReader : ICoopCatalogueReader
{
    private readonly IModuleBins bins;
    private readonly IAssemblyReader assemblies;
    private readonly IHarmonyPatchReader patches;

    public CoopCatalogueReader(IModuleBins bins, IAssemblyReader assemblies, IHarmonyPatchReader patches)
    {
        this.bins = bins;
        this.assemblies = assemblies;
        this.patches = patches;
    }

    public CoopCatalogue Read(string coopFolder, string? gameFolder)
    {
        var version = SubModuleXml.Read(Path.Combine(coopFolder, "SubModule.xml")).Version;
        var coopBins = bins.ExistingBins(coopFolder);
        if (coopBins.Count == 0) throw new DirectoryNotFoundException($"No bin folders in the Coop module {coopFolder}");
        var gameBins = gameFolder == null ? Array.Empty<string>() : bins.GameBins(gameFolder);

        var targets = new SortedSet<string>(StringComparer.Ordinal);
        var scannedImages = new HashSet<string?>();
        var unresolvedPatches = new List<OpenMethod>();
        var unreadableBodies = new List<OpenMethod>();
        var unreadableDlls = new List<ModuleAssembly>();

        foreach (var bin in coopBins)
        {
            using var resolver = new ScanResolver(assemblies);
            // A DLL shipped in both bins is scanned from the first, so the other bin backs up its dependencies.
            foreach (var folder in new[] { bin }.Concat(coopBins.Where(other => other != bin)).Concat(gameBins))
                resolver.AddSearchDirectory(folder);

            var side = Path.GetFileName(bin);
            foreach (var path in bins.Dlls(bin))
            {
                // The catalogue reads each DLL once, with the search path its patches need to resolve.
                var dll = Path.GetFileName(path);
                using var snapshot = assemblies.Read(path, resolver.Parameters);
                if (snapshot.Kind == AssemblyKind.Unreadable)
                    unreadableDlls.Add(new ModuleAssembly(side, dll, snapshot.Sha256, snapshot.Kind, snapshot.Error));
                var module = snapshot.Assembly?.MainModule;
                if (module == null) continue;

                var usesHarmony = module.AssemblyReferences.Any(reference => reference.Name == HarmonyNames.AssemblyName);
                if (!usesHarmony) continue;
                var isFirstCopy = scannedImages.Add(snapshot.Sha256);
                if (!isFirstCopy) continue;

                var sites = patches.Read(module.GetTypes());
                targets.UnionWith(sites.Sites.Select(site => site.Target).OfType<string>());
                unresolvedPatches.AddRange(sites.Sites.Where(site => site.Target == null).Select(site => new OpenMethod(side, dll, site.Source)));
                unreadableBodies.AddRange(sites.UnreadableBodies.Select(method => new OpenMethod(side, dll, method)));
            }
        }

        return new CoopCatalogue(version, targets.ToArray(), unresolvedPatches, unreadableBodies, unreadableDlls);
    }
}
