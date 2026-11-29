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
    bool HasImage(string fileName);
    void SaveImage(string fileName, byte[] data);
    /// <summary>Deletes cached images that are no longer named in the manifest.</summary>
    void DeleteImagesExcept(IEnumerable<string> fileNames);
}

/// <inheritdoc />
public class MainMenuNoticeCache : IMainMenuNoticeCache
{
    // Relative to the game's user folder, the same place CoopOptionsStore keeps coop_options.json.
    public const string FolderPath = "Configs/BannerlordCoop/Notices";

    private const string ManifestFileName = "notices.json";

    private readonly string directory;

    public MainMenuNoticeCache() : this(GetDefaultDirectory())
    {
    }

    internal MainMenuNoticeCache(string directory)
    {
        this.directory = directory;
    }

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
            File.Delete(path);
        }
    }

    // Writes beside the target first, so a crash mid-write never leaves a half written file under the real name.
    private void WriteReplacing(string fileName, byte[] data)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        var temporaryPath = path + ".tmp";
        File.WriteAllBytes(temporaryPath, data);
        if (File.Exists(path)) File.Delete(path);
        File.Move(temporaryPath, path);
    }

    // Resolved through the game's file helper so the texture loader, which takes a user folder relative path, reads the same files.
    private static string GetDefaultDirectory()
    {
        var folder = new PlatformDirectoryPath(PlatformFileType.User, FolderPath);
        var probe = TaleWorlds.Library.Common.PlatformFileHelper.GetFileFullPath(new PlatformFilePath(folder, ManifestFileName));
        return Path.GetDirectoryName(probe);
    }
}
