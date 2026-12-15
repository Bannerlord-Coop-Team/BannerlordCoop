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
    private static readonly Lazy<Regex> CommentDash =
        new(() => new Regex(CoopSourceStringScanner.LoadRule(RepoRoot(), "commentDash")));

    public static IEnumerable<object[]> Languages()
    {
        return Directory.GetDirectories(FindLanguagesDirectory())
            .Select(directory => new object[] { Path.GetFileName(directory) });
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translation_MatchesReferenceIdsPlaceholdersAndCurrentEnglish(string language)
    {
        string languagesDirectory = FindLanguagesDirectory();
        string translationPath = Path.Combine(languagesDirectory, language, $"std_coop_strings_{language}.xml");
        Dictionary<string, string> reference = LoadStrings(Path.Combine(languagesDirectory, "std_coop_strings.xml"));
        Dictionary<string, string> translation = LoadStrings(translationPath);
        Dictionary<string, string> translatedFrom = LoadSourceComments(translationPath);

        var problems = new List<string>();
        problems.AddRange(reference.Keys.Except(translation.Keys).Select(id => $"{language}/{id} is missing"));
        problems.AddRange(translation.Keys.Except(reference.Keys).Select(id => $"{language}/{id} is not in std_coop_strings.xml"));
        foreach (KeyValuePair<string, string> entry in reference)
        {
            if (!translation.TryGetValue(entry.Key, out string? translated)) continue;

            bool placeholdersMatch = Placeholders(entry.Value).SetEquals(Placeholders(translated));
            if (!placeholdersMatch)
            {
                problems.Add($"{language}/{entry.Key}: placeholders differ from English \"{entry.Value}\"");
            }

            bool translatedFromCurrentEnglish = translatedFrom.TryGetValue(entry.Key, out string? source) && source == ToCommentText(entry.Value);
            if (!translatedFromCurrentEnglish)
            {
                problems.Add($"{language}/{entry.Key} was translated from outdated English; run Sync-Translations.ps1");
            }
        }

        Assert.Empty(problems);
    }

    // Text that reads the same in every language, so English in each file is the translation.
    private static readonly HashSet<string> SameInEveryLanguage = new()
    {
        "coop_player_list_presence_names",
        "str_coop_menu_discord",
        "str_coop_options_network_unit",
        "str_coop_player_delete_denied_line",
    };

    [Fact]
    public void Translations_AreNotEnglishInEveryLanguage()
    {
        string languagesDirectory = FindLanguagesDirectory();
        Dictionary<string, string> reference = LoadStrings(Path.Combine(languagesDirectory, "std_coop_strings.xml"));
        List<Dictionary<string, string>> translations = Languages()
            .Select(row => (string)row[0])
            .Select(language => LoadStrings(Path.Combine(languagesDirectory, language, $"std_coop_strings_{language}.xml")))
            .ToList();

        List<string> untranslated = reference
            .Where(entry => !SameInEveryLanguage.Contains(entry.Key))
            .Where(entry => translations.All(translation =>
                translation.TryGetValue(entry.Key, out string? text) && text == entry.Value))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(untranslated.Count == 0,
            "Still English in every language file; translate them:\n" + string.Join("\n", untranslated));
    }

    // The game loads a translation only through language_data.xml, and only when its tag names the same language.
    [Theory]
    [MemberData(nameof(Languages))]
    public void LanguageData_RegistersTheTranslationFile(string language)
    {
        string languagesDirectory = FindLanguagesDirectory();
        string languageDataPath = Path.Combine(languagesDirectory, language, "language_data.xml");
        Assert.True(File.Exists(languageDataPath), $"{language} has no language_data.xml");

        XElement languageData = XDocument.Load(languageDataPath).Root!;
        string registeredPath = languageData.Element("LanguageFile")?.Attribute("xml_path")?.Value ?? string.Empty;
        Assert.Equal($"{language}/std_coop_strings_{language}.xml", registeredPath);

        XElement strings = XDocument.Load(Path.Combine(languagesDirectory, registeredPath)).Root!;
        string? tagLanguage = strings.Element("tags")?.Element("tag")?.Attribute("language")?.Value;
        Assert.Equal(languageData.Attribute("id")?.Value, tagLanguage);
    }

    [Fact]
    public void Reference_MatchesSourceStrings()
    {
        Dictionary<string, string> reference = LoadStrings(Path.Combine(FindLanguagesDirectory(), "std_coop_strings.xml"));
        (Dictionary<string, string> source, List<string> problems) = CoopSourceStringScanner.Scan(RepoRoot());

        problems.AddRange(source.Keys.Except(reference.Keys).Select(id => $"{id} is missing from std_coop_strings.xml"));
        problems.AddRange(reference.Keys.Except(source.Keys).Select(id => $"{id} is no longer in the source"));
        problems.AddRange(source
            .Where(entry => reference.TryGetValue(entry.Key, out string? english) && english != entry.Value)
            .Select(entry => $"{entry.Key} has different English in the source"));

        Assert.True(problems.Count == 0,
            "Fix these, then run tools/localization/Sync-Translations.ps1 and translate the new entries:\n" +
            string.Join("\n", problems));
    }

    private static Dictionary<string, string> LoadStrings(string path)
    {
        return XDocument.Load(path)
            .Descendants("string")
            .ToDictionary(element => element.Attribute("id")!.Value, element => element.Attribute("text")!.Value);
    }

    // The "<!-- English -->" comment after each entry records the English it was translated from.
    private static Dictionary<string, string> LoadSourceComments(string path)
    {
        return XDocument.Load(path)
            .Descendants("string")
            .Where(element => element.NextNode is XComment)
            .ToDictionary(element => element.Attribute("id")!.Value, element => ((XComment)element.NextNode!).Value);
    }

    // The format Sync-Translations.ps1 writes, from the shared commentDash rule in scan-rules.json.
    private static string ToCommentText(string english) => " " + CommentDash.Value.Replace(english, "- ") + " ";

    private static HashSet<string> Placeholders(string text)
    {
        return new HashSet<string>(Placeholder.Matches(text).Select(match => match.Value));
    }

    private static string RepoRoot() => Path.GetFullPath(Path.Combine(FindLanguagesDirectory(), "..", "..", ".."));

    private static string FindLanguagesDirectory([CallerFilePath] string sourceFile = "")
    {
        var sourceDirectory = Path.GetDirectoryName(sourceFile);
        return Path.GetFullPath(Path.Combine(sourceDirectory!,
            "..", "..", "..", "deploy", "ModuleData", "Languages"));
    }
}
