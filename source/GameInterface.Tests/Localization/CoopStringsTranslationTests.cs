using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace GameInterface.Tests.Localization;

public class CoopStringsTranslationTests
{
    // Variables like {NAME}, plus conditional markers like {?PLAYER.GENDER}, {?} and {\?}.
    private static readonly Regex Placeholder = new(@"\{\\?\??[A-Z0-9_.]*\}");

    // Mirrors Sync-Translations.ps1: a plain C# literal starting with {=id}, plus literals "+"-joined onto it.
    private const string Literal = @"""((?:[^""\\\r\n]|\\.)*)""";
    private static readonly Regex SourceString = new(
        @"(?<![@$])""\{=((?:str_coop_|coop_)[A-Za-z0-9_.\-]*)\}((?:[^""\\\r\n]|\\.)*)""((?:\s*\+\s*" + Literal + ")*)");
    private static readonly Regex XmlString = new(@"^\{=((?:str_coop_|coop_)[A-Za-z0-9_.\-]*)\}(.*)$", RegexOptions.Singleline);

    public static IEnumerable<object[]> Languages()
    {
        return Directory.GetDirectories(FindLanguagesDirectory())
            .Where(directory => File.Exists(Path.Combine(directory, "language_data.xml")))
            .Select(directory => new object[] { Path.GetFileName(directory) });
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translation_MatchesReferenceIdsAndPlaceholders(string language)
    {
        string languagesDirectory = FindLanguagesDirectory();
        Dictionary<string, string> reference = LoadStrings(Path.Combine(languagesDirectory, "std_coop_strings.xml"));
        Dictionary<string, string> translation = LoadStrings(
            Path.Combine(languagesDirectory, language, $"std_coop_strings_{language}.xml"));

        Assert.Equal(reference.Keys.OrderBy(id => id), translation.Keys.OrderBy(id => id));
        List<string> mismatches = reference
            .Where(entry => !Placeholders(entry.Value).SetEquals(Placeholders(translation[entry.Key])))
            .Select(entry => $"{language}/{entry.Key}: English \"{entry.Value}\"")
            .ToList();

        Assert.Empty(mismatches);
    }

    [Fact]
    public void Reference_MatchesSourceStrings()
    {
        Dictionary<string, string> reference = LoadStrings(Path.Combine(FindLanguagesDirectory(), "std_coop_strings.xml"));
        Dictionary<string, string> source = LoadSourceStrings();

        var problems = new List<string>();
        problems.AddRange(source.Keys.Except(reference.Keys).Select(id => $"{id} is missing from std_coop_strings.xml"));
        problems.AddRange(reference.Keys.Except(source.Keys).Select(id => $"{id} is no longer in the source"));
        problems.AddRange(source
            .Where(entry => reference.TryGetValue(entry.Key, out string? english) && english != entry.Value)
            .Select(entry => $"{entry.Key} has different English in the source"));

        Assert.True(problems.Count == 0,
            "Run tools/localization/Sync-Translations.ps1 and translate the new entries:\n" + string.Join("\n", problems));
    }

    private static Dictionary<string, string> LoadSourceStrings()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(FindLanguagesDirectory(), "..", "..", ".."));
        var strings = new Dictionary<string, string>();

        IEnumerable<string> csFiles = Directory
            .EnumerateFiles(Path.Combine(repoRoot, "source"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]|[\\/][^\\/]*Tests[^\\/]*[\\/]"));
        foreach (string file in csFiles)
        {
            foreach (Match match in SourceString.Matches(File.ReadAllText(file)))
            {
                string text = match.Groups[2].Value + string.Concat(
                    Regex.Matches(match.Groups[3].Value, Literal).Select(part => part.Groups[1].Value));
                strings.TryAdd(match.Groups[1].Value, Unescape(text));
            }
        }

        foreach (string file in Directory.EnumerateFiles(Path.Combine(repoRoot, "deploy", "ModuleData"), "*.xml"))
        {
            foreach (XAttribute attribute in XDocument.Load(file).Descendants().Attributes())
            {
                Match match = XmlString.Match(attribute.Value);
                if (match.Success) strings.TryAdd(match.Groups[1].Value, match.Groups[2].Value);
            }
        }

        return strings;
    }

    private static string Unescape(string literal)
    {
        return Regex.Replace(literal, @"\\([""\\nt])", match => match.Groups[1].Value switch
        {
            "n" => "\n",
            "t" => "\t",
            string other => other,
        });
    }

    private static Dictionary<string, string> LoadStrings(string path)
    {
        return XDocument.Load(path)
            .Descendants("string")
            .ToDictionary(element => element.Attribute("id")!.Value, element => element.Attribute("text")!.Value);
    }

    private static HashSet<string> Placeholders(string text)
    {
        return new HashSet<string>(Placeholder.Matches(text).Select(match => match.Value));
    }

    private static string FindLanguagesDirectory([CallerFilePath] string sourceFile = "")
    {
        var sourceDirectory = Path.GetDirectoryName(sourceFile);
        return Path.GetFullPath(Path.Combine(sourceDirectory!,
            "..", "..", "..", "deploy", "ModuleData", "Languages"));
    }
}
