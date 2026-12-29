using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TaleWorlds.Library;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>Keeps the last good notices manifest and its images on disk for when the website can't be reached.</summary>
public interface IMainMenuNoticeCache
{
    bool TryLoadManifest(out string json);
    void SaveManifest(string json);
    /// <summary>The cached image file as expected by the game's texture loader.</summary>
    PlatformFilePath GetImagePath(MainMenuNotice notice);
    bool HasImage(MainMenuNotice notice);
    void SaveImage(MainMenuNotice notice, byte[] data);
    /// <summary>Deletes cached images that are no longer named in the manifest.</summary>
    void DeleteImagesExcept(IEnumerable<MainMenuNotice> notices);
}

/// <inheritdoc />
public class MainMenuNoticeCache : IMainMenuNoticeCache
{
    private const string ManifestFileName = "notices.json";

    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticeCache>();

    private readonly PlatformDirectoryPath folder;
    private readonly Lazy<string> directory;

    public MainMenuNoticeCache(string folderPath) : this(folderPath, null)
    {
    }

    internal MainMenuNoticeCache(string folderPath, string directory)
    {
        folder = new PlatformDirectoryPath(PlatformFileType.User, folderPath);
        this.directory = new Lazy<string>(() => directory ?? GetDirectory(folder));
    }

    public bool TryLoadManifest(out string json)
    {
        json = null;
        var path = Path.Combine(directory.Value, ManifestFileName);
        if (!File.Exists(path)) return false;

        json = File.ReadAllText(path, Encoding.UTF8);
        return true;
    }

    public void SaveManifest(string json) => WriteReplacing(ManifestFileName, Encoding.UTF8.GetBytes(json));

    public PlatformFilePath GetImagePath(MainMenuNotice notice) => new PlatformFilePath(folder, GetImageFileName(notice));

    public bool HasImage(MainMenuNotice notice) => File.Exists(Path.Combine(directory.Value, GetImageFileName(notice)));

    public void SaveImage(MainMenuNotice notice, byte[] data) => WriteReplacing(GetImageFileName(notice), data);

    public void DeleteImagesExcept(IEnumerable<MainMenuNotice> notices)
    {
        var cacheDirectory = directory.Value;
        if (!Directory.Exists(cacheDirectory)) return;

        var keep = new HashSet<string>(notices.Select(GetImageFileName), StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(cacheDirectory, "*.png"))
        {
            if (keep.Contains(Path.GetFileName(path))) continue;

            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // Another game instance on this machine can still have it open; the next refresh tries again.
                Logger.Debug(exception, "Could not delete old main menu notice image {Path}", path);
            }
        }
    }

    // The manifest parser restricts IDs to lowercase letters, digits and hyphens.
    private static string GetImageFileName(MainMenuNotice notice) => notice.Id + ".png";

    // Written beside the target under a unique name and swapped in, so a crash or a second game instance writing
    // the same file never leaves a half written file under the real name.
    private void WriteReplacing(string fileName, byte[] data)
    {
        var cacheDirectory = directory.Value;
        Directory.CreateDirectory(cacheDirectory);
        var path = Path.Combine(cacheDirectory, fileName);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, data);
            if (File.Exists(path)) File.Replace(temporaryPath, path, null);
            else File.Move(temporaryPath, path);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    // GetFileFullPath only resolves files, so resolve the manifest and keep its folder.
    private static string GetDirectory(PlatformDirectoryPath folder)
    {
        var manifestPath = new PlatformFilePath(folder, ManifestFileName);
        return Path.GetDirectoryName(manifestPath.FileFullPath);
    }
}
