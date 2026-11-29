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
    /// <summary>The cache folder relative to the game's user folder, which is what the texture loader takes.</summary>
    string FolderPath { get; }
    bool TryLoadManifest(out string json);
    void SaveManifest(string json);
    bool HasImage(string fileName);
    void SaveImage(string fileName, byte[] data);
    /// <summary>Deletes cached images that are no longer named in the manifest.</summary>
    void DeleteImagesExcept(IEnumerable<string> fileNames);
}

/// <inheritdoc />
public class MainMenuNoticeCache : IMainMenuNoticeCache
{
    // Beside CoopOptionsStore's coop_options.json in the game's user folder.
    public const string DefaultFolderPath = "Configs/BannerlordCoop/Notices";

    private const string ManifestFileName = "notices.json";

    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticeCache>();

    private readonly string directory;

    public MainMenuNoticeCache(string folderPath) : this(folderPath, GetDirectory(folderPath))
    {
    }

    internal MainMenuNoticeCache(string folderPath, string directory)
    {
        FolderPath = folderPath;
        this.directory = directory;
    }

    public string FolderPath { get; }

    public bool TryLoadManifest(out string json)
    {
        json = null;
        var path = Path.Combine(directory, ManifestFileName);
        if (!File.Exists(path)) return false;

        json = File.ReadAllText(path, Encoding.UTF8);
        return true;
    }

    public void SaveManifest(string json) => WriteReplacing(ManifestFileName, Encoding.UTF8.GetBytes(json));

    public bool HasImage(string fileName) => File.Exists(Path.Combine(directory, fileName));

    public void SaveImage(string fileName, byte[] data) => WriteReplacing(fileName, data);

    public void DeleteImagesExcept(IEnumerable<string> fileNames)
    {
        if (!Directory.Exists(directory)) return;

        var keep = new HashSet<string>(fileNames, StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(directory, "*.png").Where(path => !keep.Contains(Path.GetFileName(path))))
        {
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

    // Written beside the target under a unique name and swapped in, so a crash or a second game instance writing
    // the same file never leaves a half written file under the real name.
    private void WriteReplacing(string fileName, byte[] data)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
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

    // Resolved through the game's file helper so it matches the folder the texture loader reads.
    private static string GetDirectory(string folderPath)
    {
        var folder = new PlatformDirectoryPath(PlatformFileType.User, folderPath);
        var probe = TaleWorlds.Library.Common.PlatformFileHelper.GetFileFullPath(new PlatformFilePath(folder, ManifestFileName));
        return Path.GetDirectoryName(probe);
    }
}
