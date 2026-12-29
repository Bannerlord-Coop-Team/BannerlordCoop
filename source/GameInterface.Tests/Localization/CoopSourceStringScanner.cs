using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GameInterface.Tests.Localization;

/// <summary>
/// Finds the mod's {=id} strings in source/**/*.cs and deploy/ModuleData/*.xml with the rules in
/// tools/localization/scan-rules.json, which Sync-Translations.ps1 also reads.
/// </summary>
internal sealed class CoopSourceStringScanner
{
    private readonly Regex excludedPath;
    private readonly Regex sourceString;
    private readonly Regex joinedToMore;
    private readonly Regex modToken;
    private readonly Regex xmlString;
    private readonly Regex escape;
    private readonly Dictionary<string, string> strings = new();
    private readonly Dictionary<string, string> sources = new();
    private readonly List<string> problems = new();

    private CoopSourceStringScanner(string repoRoot)
    {
        using JsonDocument rules = ReadRules(repoRoot);
        Regex Rule(string name) => new(Expand(rules, name));

        excludedPath = Rule("excludedPath");
        sourceString = Rule("sourceString");
        joinedToMore = Rule("joinedToMore");
        modToken = Rule("modToken");
        xmlString = Rule("xmlString");
        escape = Rule("escape");
    }

    /// <summary>
    /// Every id with its English, and the problems the script stops on: an id it can't read whole, and one id with two texts.
    /// </summary>
    public static (Dictionary<string, string> Strings, List<string> Problems) Scan(string repoRoot)
    {
        var scanner = new CoopSourceStringScanner(repoRoot);
        scanner.ScanCSharp(repoRoot);
        scanner.ScanXml(repoRoot);
        return (scanner.strings, scanner.problems);
    }

    /// <summary>One pattern from scan-rules.json, for tests that share a rule with Sync-Translations.ps1.</summary>
    internal static string LoadRule(string repoRoot, string name)
    {
        using JsonDocument rules = ReadRules(repoRoot);
        return Expand(rules, name);
    }

    // Same expansion as Sync-Translations.ps1.
    private static string Expand(JsonDocument rules, string name)
    {
        string Get(string key) => rules.RootElement.GetProperty(key).GetString()!;
        return Get(name).Replace("%id%", Get("id")).Replace("%literalBody%", Get("literalBody"));
    }

    private static JsonDocument ReadRules(string repoRoot) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "tools", "localization", "scan-rules.json")));

    private void ScanCSharp(string repoRoot)
    {
        // Relative, so a checkout under a "Tests" folder isn't excluded whole.
        IEnumerable<string> files = Directory
            .EnumerateFiles(Path.Combine(repoRoot, "source"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !excludedPath.IsMatch(Path.GetRelativePath(repoRoot, file)))
            .OrderBy(file => file, StringComparer.Ordinal);
        foreach (string file in files)
        {
            ScanCSharpSource(File.ReadAllText(file), Path.GetFileName(file));
        }
    }

    private void ScanCSharpSource(string content, string fileName)
    {
        var readTokens = new HashSet<int>();
        foreach (Match match in sourceString.Matches(content))
        {
            // The "{=" right after the opening quote.
            readTokens.Add(match.Index + 1);
            string id = match.Groups["id"].Value;
            if (joinedToMore.IsMatch(content, match.Index + match.Length))
            {
                problems.Add($"{id} in {fileName} is joined to a non-literal, so only part of its text is read");
            }

            string joinedText = string.Concat(match.Groups["part"].Captures.Select(part => part.Value));
            string text = match.Groups["text"].Value + joinedText;
            Add(id, Unescape(text), fileName);
        }

        foreach (Match token in modToken.Matches(content))
        {
            if (!readTokens.Contains(token.Index))
            {
                problems.Add($"{token.Groups["id"].Value} in {fileName} is not in a plain string literal");
            }
        }
    }

    private void ScanXml(string repoRoot)
    {
        IEnumerable<string> files = Directory
            .EnumerateFiles(Path.Combine(repoRoot, "deploy", "ModuleData"), "*.xml")
            .OrderBy(file => file, StringComparer.Ordinal);
        foreach (string file in files)
        {
            foreach (XAttribute attribute in XDocument.Load(file).Descendants().Attributes())
            {
                Match match = xmlString.Match(attribute.Value);
                if (match.Success) Add(match.Groups["id"].Value, match.Groups["text"].Value, Path.GetFileName(file));
            }
        }
    }

    private void Add(string id, string text, string where)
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

    private string Unescape(string text)
    {
        return escape.Replace(text, match => match.Groups["escaped"].Value switch
        {
            "n" => "\n",
            "t" => "\t",
            string other => other,
        });
    }
}
