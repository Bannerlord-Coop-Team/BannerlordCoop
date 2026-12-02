namespace CoopCompatScan.Tests;

/// <summary>Builds throwaway module folders laid out like the game's, and deletes them with the test.</summary>
internal sealed class TempModules : IDisposable
{
    internal const string Client = "Win64_Shipping_Client";
    internal const string Server = "Win64_Shipping_Server";

    internal string Root { get; } = Directory.CreateTempSubdirectory("coop-compat-scan-").FullName;

    /// <summary>A module folder with a SubModule.xml that declares the given DLLs.</summary>
    internal string Module(string id, params string[] declaredDlls)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, id)).FullName;
        var subModules = string.Concat(declaredDlls.Select(dll => $"<SubModule><DLLName value=\"{dll}\" /></SubModule>"));
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"""
            <Module>
                <Id value="{id}" />
                <Name value="{id}" />
                <Version value="v1.2.3" />
                <SubModules>{subModules}</SubModules>
            </Module>
            """);
        return folder;
    }

    /// <summary>The client or server bin folder under a module or game folder, created when it isn't there.</summary>
    internal static string Bin(string folder, string side) => Directory.CreateDirectory(Path.Combine(folder, "bin", side)).FullName;

    /// <summary>Copies this test assembly, which holds the patch fixtures, into a bin folder under the given name.</summary>
    internal static void CopyFixtures(string bin, string name) =>
        File.Copy(typeof(TempModules).Assembly.Location, Path.Combine(bin, name));

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
