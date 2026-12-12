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
        foreach (KeyValuePair<string, string> entry in reference)
        {
            Assert.True(
                Placeholders(entry.Value).SetEquals(Placeholders(translation[entry.Key])),
                $"{language}/{entry.Key} has placeholders that differ from the English \"{entry.Value}\".");
        }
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
