using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>Reads the website's notices manifest into the notices the main menu can show.</summary>
public interface IMainMenuNoticeManifestParser
{
    /// <summary>
    /// Returns false when the manifest itself is unusable, including one whose notices are all invalid. Otherwise
    /// returns its valid notices in display order, skipping single notices with a bad field or a link outside our
    /// own sites. An empty notices list is valid and means there is nothing to show.
    /// </summary>
    bool TryParse(string json, Uri manifestUrl, out IReadOnlyList<MainMenuNotice> notices);
}

/// <inheritdoc />
public class MainMenuNoticeManifestParser : IMainMenuNoticeManifestParser
{
    public const int SupportedVersion = 1;
    public const int MaxNotices = 10;
    public const int MaxCaptionLength = 80;

    private const string ModDbModPath = "/mods/bannerlord-coop";
    private const string CompetitionHost = "competition.taleworlds.com";
    private const string CompetitionVotePath = "/vote";

    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticeManifestParser>();
    private static readonly Regex IdPattern = new Regex("^[a-z0-9-]{1,64}$");

    public bool TryParse(string json, Uri manifestUrl, out IReadOnlyList<MainMenuNotice> notices)
    {
        notices = Array.Empty<MainMenuNotice>();
        if (string.IsNullOrWhiteSpace(json)) return false;

        // A byte order mark from the site's tooling would otherwise fail the parse on every launch.
        json = json.TrimStart('\uFEFF');

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            Logger.Warning(exception, "Main menu notices manifest is not valid json");
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("version", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out var version) ||
                version != SupportedVersion ||
                !root.TryGetProperty("notices", out var noticesElement) ||
                noticesElement.ValueKind != JsonValueKind.Array)
            {
                Logger.Warning("Main menu notices manifest has an unsupported version or no notices list");
                return false;
            }

            var parsed = new List<MainMenuNotice>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in noticesElement.EnumerateArray())
            {
                if (TryReadNotice(element, manifestUrl, out var notice) && ids.Add(notice.Id))
                {
                    parsed.Add(notice);
                    continue;
                }

                Logger.Warning("Skipped an invalid main menu notice: {Notice}", element.GetRawText());
            }

            // Every notice failing (a renamed field, images on another host) is a broken manifest, so the last good
            // cache stays instead of being replaced by nothing.
            if (parsed.Count == 0 && noticesElement.GetArrayLength() > 0)
            {
                Logger.Warning("Every main menu notice in the manifest was invalid");
                return false;
            }

            notices = parsed
                .OrderBy(notice => notice.Order)
                .ThenBy(notice => notice.Id, StringComparer.Ordinal)
                .Take(MaxNotices)
                .ToList();
            return true;
        }
    }

    private static bool TryReadNotice(JsonElement element, Uri manifestUrl, out MainMenuNotice notice)
    {
        notice = null;
        if (element.ValueKind != JsonValueKind.Object) return false;

        if (!TryGetString(element, "id", out var id) || !IdPattern.IsMatch(id)) return false;

        if (!element.TryGetProperty("order", out var orderElement) ||
            orderElement.ValueKind != JsonValueKind.Number ||
            !orderElement.TryGetInt32(out var order)) return false;

        if (!TryGetString(element, "caption", out var caption)) return false;
        caption = caption.Trim();
        if (caption.Length == 0 || caption.Length > MaxCaptionLength ||
            caption.IndexOfAny(new[] { '\r', '\n' }) >= 0) return false;

        if (!TryGetString(element, "imageUrl", out var image) ||
            !Uri.TryCreate(manifestUrl, image, out var imageUrl) ||
            !IsSameOrigin(imageUrl, manifestUrl) ||
            !imageUrl.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;

        if (!TryGetString(element, "linkUrl", out var link) ||
            !Uri.TryCreate(link, UriKind.Absolute, out var linkUrl) ||
            !IsAllowedLink(linkUrl)) return false;

        notice = new MainMenuNotice(id, order, imageUrl, caption, linkUrl);
        return true;
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = null;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;

        value = property.GetString();
        return value != null;
    }

    // Images come from the site that served the manifest, so a preview or local copy of the website works as is.
    private static bool IsSameOrigin(Uri url, Uri manifestUrl)
    {
        return url.IsAbsoluteUri &&
               url.UserInfo.Length == 0 &&
               string.Equals(url.Scheme, manifestUrl.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(url.Host, manifestUrl.Host, StringComparison.OrdinalIgnoreCase) &&
               url.Port == manifestUrl.Port;
    }

    // Only our own site, the ModDB mod page and TaleWorlds' War Sails Modding Competition vote page are opened in the
    // browser. The vote page refuses a query, because its ?vote=<id> casts a vote right after the Steam login.
    private static bool IsAllowedLink(Uri link)
    {
        if (link.Scheme != Uri.UriSchemeHttps || !link.IsDefaultPort || link.UserInfo.Length != 0) return false;

        var host = link.Host;
        if (string.Equals(host, "bannerlordcoop.com", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "www.bannerlordcoop.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(host, CompetitionHost, StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(link.AbsolutePath, CompetitionVotePath, StringComparison.OrdinalIgnoreCase) &&
                   link.Query.Length == 0;
        }

        if (!string.Equals(host, "moddb.com", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(host, "www.moddb.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = link.AbsolutePath.TrimEnd('/');
        return string.Equals(path, ModDbModPath, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(ModDbModPath + "/", StringComparison.OrdinalIgnoreCase);
    }
}
