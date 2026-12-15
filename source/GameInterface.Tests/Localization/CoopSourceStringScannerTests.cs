using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace GameInterface.Tests.Localization;

public class CoopSourceStringScannerTests : IDisposable
{
    private const string Source = @"
class Sample
{
    string Joined(string variable) => ""{=str_coop_x}A"" + ""B"" + variable;
    string Interpolated(string name) => $""{=str_coop_y}Hi {name}"";
    string Verbatim => @""{=str_coop_v}Text"";
    string Duplicate => ""{=str_coop_dup}One"";
    string Escaped => ""{=str_coop_lines}First\nSecond \""quoted\"" a\\b"";
    string Split => ""{=str_coop_split}First "" + ""second"";
}";

    private const string Xml = @"<Module><Item name=""{=str_coop_dup}Two"" /></Module>";

    private readonly string root = Path.Combine(Path.GetTempPath(), "CoopScanTests-" + Guid.NewGuid().ToString("N"));

    public CoopSourceStringScannerTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "tools", "localization"));
        Directory.CreateDirectory(Path.Combine(root, "source"));
        Directory.CreateDirectory(Path.Combine(root, "deploy", "ModuleData"));
        File.Copy(RealRulesPath(), Path.Combine(root, "tools", "localization", "scan-rules.json"));
        File.WriteAllText(Path.Combine(root, "source", "Sample.cs"), Source);
        File.WriteAllText(Path.Combine(root, "deploy", "ModuleData", "strings.xml"), Xml);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void Scan_ReportsEveryGuardedProblem()
    {
        (_, List<string> problems) = CoopSourceStringScanner.Scan(root);

        Assert.Equal(new[]
        {
            "str_coop_x in Sample.cs is joined to a non-literal, so only part of its text is read",
            "str_coop_y in Sample.cs is not in a plain string literal",
            "str_coop_v in Sample.cs is not in a plain string literal",
            "str_coop_dup has different text in Sample.cs and strings.xml",
        }, problems);
    }

    [Fact]
    public void Scan_ReadsWholeLiteralText()
    {
        (Dictionary<string, string> strings, _) = CoopSourceStringScanner.Scan(root);

        Assert.Equal("First\nSecond \"quoted\" a\\b", strings["str_coop_lines"]);
        Assert.Equal("First second", strings["str_coop_split"]);
        Assert.False(strings.ContainsKey("str_coop_y"));
    }

    private static string RealRulesPath([CallerFilePath] string sourceFile = "")
    {
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!,
            "..", "..", "..", "tools", "localization", "scan-rules.json"));
    }
}
