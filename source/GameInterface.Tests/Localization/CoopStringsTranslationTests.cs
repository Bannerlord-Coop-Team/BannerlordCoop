using System;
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
    private const string Literal = @"""(?<part>(?:[^""\\\r\n]|\\.)*)""";
    private static readonly Regex SourceString = new(
        @"(?<![@$])""\{=(?<id>(?:str_coop_|coop_)[A-Za-z0-9_.\-]*)\}(?<text>(?:[^""\\\r\n]|\\.)*)""(?<joined>(?:\s*\+\s*" + Literal + ")*)");
    private static readonly Regex JoinedToMore = new(@"\G\s*\+");
    private static readonly Regex ModToken = new(@"\{=(?<id>(?:str_coop_|coop_)[A-Za-z0-9_.\-]*)\}");
    private static readonly Regex XmlString = new(@"^\{=(?<id>(?:str_coop_|coop_)[A-Za-z0-9_.\-]*)\}(?<text>.*)$", RegexOptions.Singleline);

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
        var problems = new List<string>();
        Dictionary<string, string> source = LoadSourceStrings(problems);

        problems.AddRange(source.Keys.Except(reference.Keys).Select(id => $"{id} is missing from std_coop_strings.xml"));
        problems.AddRange(reference.Keys.Except(source.Keys).Select(id => $"{id} is no longer in the source"));
        problems.AddRange(source
            .Where(entry => reference.TryGetValue(entry.Key, out string? english) && english != entry.Value)
            .Select(entry => $"{entry.Key} has different English in the source"));

        Assert.True(problems.Count == 0,
            "Fix these, then run tools/localization/Sync-Translations.ps1 and translate the new entries:\n" +
            string.Join("\n", problems));
    }

    // Records the same problems the script stops on: an id it can't read whole, and one id with two texts.
    private static Dictionary<string, string> LoadSourceStrings(List<string> problems)
    {
        string repoRoot = Path.GetFullPath(Path.Combine(FindLanguagesDirectory(), "..", "..", ".."));
        var strings = new Dictionary<string, string>();
        var sources = new Dictionary<string, string>();

        void Add(string id, string text, string where)
        {
            if (!strings.TryGetValue(id, out string? existing))
            {
                strings[id] = text;
                sources[id] = where;
            }
            else if (existing != text)
            {
                problems.Add($"{id} has different text in {sources[id]} and {where}");
            }
        }

        IEnumerable<string> csFiles = Directory
            .EnumerateFiles(Path.Combine(repoRoot, "source"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]|[\\/][^\\/]*Tests[^\\/]*[\\/]"))
            .OrderBy(file => file, StringComparer.Ordinal);
        foreach (string file in csFiles)
        {
            string content = File.ReadAllText(file);
            string name = Path.GetFileName(file);
            var readTokens = new HashSet<int>();
            foreach (Match match in SourceString.Matches(content))
            {
                // The "{=" right after the opening quote.
                readTokens.Add(match.Index + 1);
                string id = match.Groups["id"].Value;
                if (JoinedToMore.IsMatch(content, match.Index + match.Length))
                {
                    problems.Add($"{id} in {name} is joined to a non-literal, so only part of its text is read");
                }

                string text = match.Groups["text"].Value + string.Concat(
                    Regex.Matches(match.Groups["joined"].Value, Literal).Select(part => part.Groups["part"].Value));
                Add(id, Unescape(text), name);
            }

            problems.AddRange(ModToken.Matches(content)
                .Where(token => !readTokens.Contains(token.Index))
                .Select(token => $"{token.Groups["id"].Value} in {name} is not in a plain string literal"));
        }

        foreach (string file in Directory.EnumerateFiles(Path.Combine(repoRoot, "deploy", "ModuleData"), "*.xml")
            .OrderBy(file => file, StringComparer.Ordinal))
        {
            foreach (XAttribute attribute in XDocument.Load(file).Descendants().Attributes())
            {
                Match match = XmlString.Match(attribute.Value);
                if (match.Success) Add(match.Groups["id"].Value, match.Groups["text"].Value, Path.GetFileName(file));
            }
        }

        return strings;
    }

    private static string Unescape(string literal)
    {
        return Regex.Replace(literal, @"\\(?<escaped>[""\\nt])", match => match.Groups["escaped"].Value switch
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
