using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;

namespace CoopCompatScan;

/// <summary>Prints offline module inventories and the optional Coop patch catalogue as JSON.</summary>
internal static class Program
{
    private const int ReadFailed = 1;
    private const int UsageError = 2;

    private const string Usage = """
        Usage: CoopCompatScan scan <module>... [--coop <module> [--game <installation>]]

        Reads DLL metadata and hashes without loading modules into the runtime.
        The report lists each module's DLLs and the declared DLLs it lacks.
        --coop adds the methods the Coop module patches, and --game lets that
        lookup read the game's own types and the Harmony module's attributes.
        """;

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["--help"] or ["-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        if (!ScanArguments.TryParse(args, out var arguments, out var problem))
        {
            error.WriteLine(problem);
            return UsageError;
        }

        // The tool has no container, so it builds its readers itself.
        IModuleBins bins = new ModuleBins();
        IAssemblyReader assemblies = new AssemblyReader();
        IModuleInventoryReader inventories = new ModuleInventoryReader(bins, assemblies);
        ICoopCatalogueReader catalogues = new CoopCatalogueReader(bins, assemblies, new HarmonyPatchReader());

        var catalogue = arguments.Coop == null
            ? null
            : ReadFolder(arguments.Coop, coop => catalogues.Read(coop, arguments.Game), error);
        var modules = arguments.Modules.Select(folder => ReadFolder(folder, inventories.Read, error)).ToArray();

        var json = new JsonSerializerOptions { WriteIndented = true };
        json.Converters.Add(new JsonStringEnumConverter());
        output.WriteLine(JsonSerializer.Serialize(new { Coop = catalogue, Modules = modules.Where(module => module != null) }, json));

        var catalogueFailed = arguments.Coop != null && catalogue == null;
        return catalogueFailed || modules.Contains(null) ? ReadFailed : 0;
    }

    /// <summary>Reads one folder. A missing, locked or malformed folder is reported and the scan goes on to the next.</summary>
    private static T? ReadFolder<T>(string folder, Func<string, T> read, TextWriter error) where T : class
    {
        try
        {
            return read(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            error.WriteLine($"{folder}: {exception.Message}");
            return null;
        }
    }

    /// <summary>The folders named on the command line.</summary>
    private sealed record ScanArguments(IReadOnlyList<string> Modules, string? Coop, string? Game)
    {
        private const string CoopOption = "--coop";
        private const string GameOption = "--game";

        /// <summary>Reads the command line, or says what is wrong with it.</summary>
        internal static bool TryParse(string[] args, [NotNullWhen(true)] out ScanArguments? arguments,
            [NotNullWhen(false)] out string? problem)
        {
            arguments = null;
            problem = Usage;
            if (args.Length == 0 || args[0] != "scan") return false;

            var modules = new List<string>();
            var folders = new Dictionary<string, string>();
            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                {
                    modules.Add(arg);
                    continue;
                }
                if (arg is not (CoopOption or GameOption))
                {
                    problem = $"Unknown option {arg}";
                    return false;
                }
                var hasFolder = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                if (!hasFolder)
                {
                    problem = $"{arg} needs a folder";
                    return false;
                }
                if (folders.ContainsKey(arg))
                {
                    problem = $"{arg} is given more than once";
                    return false;
                }
                i++;
                folders[arg] = args[i];
            }
            if (modules.Count == 0) return false;
            if (folders.ContainsKey(GameOption) && !folders.ContainsKey(CoopOption))
            {
                problem = $"{GameOption} is only read together with {CoopOption}";
                return false;
            }

            problem = null;
            arguments = new ScanArguments(modules, folders.GetValueOrDefault(CoopOption), folders.GetValueOrDefault(GameOption));
            return true;
        }
    }
}
