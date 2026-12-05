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
    /// returns its valid notices in display order, skipping single notices with a bad field or a link that isn't a
    /// plain https web link. An empty notices list is valid and means there is nothing to show.
    /// </summary>
    bool TryParse(string json, Uri manifestUrl, out IReadOnlyList<MainMenuNotice> notices);
}

/// <inheritdoc />
public class MainMenuNoticeManifestParser : IMainMenuNoticeManifestParser
{
    public const int SupportedVersion = 1;
    // Keep in sync with the NoticeSlide states in UIMovies/CoopMainMenuNotices.xml.
    public const int MaxNotices = 10;
    public const int MaxCaptionLength = 80;
    public const int MaxLinkLength = 2048;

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
            if (!TryGetSupportedNotices(document.RootElement, out var noticesElement))
            {
                Logger.Warning("Main menu notices manifest has an unsupported version or no notices list");
                return false;
            }

            var parsed = new List<MainMenuNotice>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in noticesElement.EnumerateArray())
            {
                if (!TryReadNotice(element, manifestUrl, out var notice))
                {
                    Logger.Warning("Skipped an invalid main menu notice: {Notice}", element.GetRawText());
                    continue;
                }

                if (!ids.Add(notice.Id))
                {
                    Logger.Warning("Skipped a duplicate main menu notice id {Id}", notice.Id);
                    continue;
                }

                parsed.Add(notice);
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

    private static bool TryGetSupportedNotices(JsonElement root, out JsonElement notices)
    {
        notices = default;
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (!TryGetInt32(root, "version", out var version) || version != SupportedVersion) return false;

        return root.TryGetProperty("notices", out notices) && notices.ValueKind == JsonValueKind.Array;
    }

    private static bool TryReadNotice(JsonElement element, Uri manifestUrl, out MainMenuNotice notice)
    {
        notice = null;
        if (element.ValueKind != JsonValueKind.Object) return false;

        if (!TryGetString(element, "id", out var id) || !IdPattern.IsMatch(id)) return false;

        if (!TryGetInt32(element, "order", out var order)) return false;

        if (!TryGetString(element, "caption", out var caption)) return false;
        caption = caption.Trim();
        if (caption.Length == 0 || caption.Length > MaxCaptionLength ||
            caption.IndexOfAny(new[] { '\r', '\n' }) >= 0) return false;

        if (!TryGetString(element, "imageUrl", out var image) ||
            !Uri.TryCreate(manifestUrl, image, out var imageUrl) ||
            !IsSameOrigin(imageUrl, manifestUrl) ||
            !imageUrl.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;

        if (!TryGetString(element, "linkUrl", out var link) ||
            link.Length > MaxLinkLength ||
            !Uri.TryCreate(link, UriKind.Absolute, out var linkUrl) ||
            !IsAllowedLink(linkUrl)) return false;

        notice = new MainMenuNotice(id, order, imageUrl, caption, linkUrl);
        return true;
    }

    private static bool TryGetInt32(JsonElement element, string name, out int value)
    {
        value = default;
        return element.TryGetProperty(name, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetInt32(out value);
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

    // The website decides where notices link, so a new link needs no mod release. The manifest comes over https from
    // our own site, so only a plain https web link is required here; the site's manifest test keeps the curated list.
    private static bool IsAllowedLink(Uri link)
    {
        return link.Scheme == Uri.UriSchemeHttps &&
               link.UserInfo.Length == 0 &&
               link.HostNameType == UriHostNameType.Dns;
    }
}
