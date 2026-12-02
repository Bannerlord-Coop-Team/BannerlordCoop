namespace CoopCompatScan;

/// <summary>Finds the client and server bin folders of a module or a game install and lists the DLLs in them.</summary>
internal interface IModuleBins
{
    /// <summary>The bin folders that exist under the folder, client before server.</summary>
    IReadOnlyList<string> ExistingBins(string folder);

    /// <summary>The game's own bin folders, then each of its modules' in name order.</summary>
    IReadOnlyList<string> GameBins(string gameFolder);

    /// <summary>The DLLs in a bin folder, in a stable order.</summary>
    IReadOnlyList<string> Dlls(string bin);
}

/// <inheritdoc cref="IModuleBins"/>
internal sealed class ModuleBins : IModuleBins
{
    private static readonly string[] Sides = { "Win64_Shipping_Client", "Win64_Shipping_Server" };

    public IReadOnlyList<string> ExistingBins(string folder) =>
        Sides.Select(side => Path.Combine(folder, "bin", side)).Where(Directory.Exists).ToArray();

    public IReadOnlyList<string> GameBins(string gameFolder)
    {
        var modules = Path.Combine(gameFolder, "Modules");
        var moduleFolders = Directory.Exists(modules)
            ? Directory.EnumerateDirectories(modules).OrderBy(path => path, StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        var bins = ExistingBins(gameFolder).Concat(moduleFolders.SelectMany(ExistingBins)).ToArray();
        if (bins.Length == 0) throw new DirectoryNotFoundException($"No bin folders in the game install {gameFolder}");
        return bins;
    }

    public IReadOnlyList<string> Dlls(string bin) =>
        Directory.EnumerateFiles(bin).Where(path => Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal).ToArray();
}
