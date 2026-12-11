using System.IO;
using System.Text;
using System.Threading.Tasks;
using TaleWorlds.SaveSystem;
using SaveResultWithMessage = TaleWorlds.Library.SaveResultWithMessage;

namespace GameInterface.Services.Heroes;

/// <summary>Writes join saves in one buffer and uses the vanilla driver to read them.</summary>
internal sealed class CoopInMemSaveDriver : ISaveDriver
{
    // Keep the vanilla driver's non-virtual Save out of the co-op driver's public API.
    private readonly InMemDriver vanilla = new InMemDriver();

    public CoopInMemSaveDriver()
    {
    }

    public CoopInMemSaveDriver(byte[] saveData)
    {
        vanilla._data = saveData;
    }

    public byte[] Data => vanilla._data;

    public Task<SaveResultWithMessage> Save(string saveName, int version, MetaData metaData, GameData gameData)
    {
        using var stream = new MemoryStream();
        metaData.Add("version", version.ToString());
        metaData.Serialize(stream);
        WriteGameData(stream, gameData);

        vanilla._data = stream.GetBuffer();
        return Task.FromResult(SaveResultWithMessage.Default);
    }

    public SaveGameFileInfo[] GetSaveGameFileInfos() => vanilla.GetSaveGameFileInfos();
    public string[] GetSaveGameFileNames() => vanilla.GetSaveGameFileNames();
    public MetaData LoadMetaData(string saveName) => vanilla.LoadMetaData(saveName);
    public LoadData Load(string saveName) => vanilla.Load(saveName);
    public bool Delete(string saveName) => vanilla.Delete(saveName);
    public bool IsSaveGameFileExists(string saveName) => vanilla.IsSaveGameFileExists(saveName);
    public bool IsWorkingAsync() => vanilla.IsWorkingAsync();

    private static void WriteGameData(MemoryStream stream, GameData gameData)
    {
        // Mirror GameData.GetData, which InMemDriver.Load reads through GameData.CreateFrom.
        // Reserve the final length before writing the sections to avoid growing the buffer mid-write.
        // The fixed fields are the Header and Strings lengths and the ObjectData and ContainerData counts.
        const long FixedPrefixFieldCount = 4;
        long prefixFieldCount = FixedPrefixFieldCount + gameData.ObjectData.Length + gameData.ContainerData.Length;
        stream.SetLength(stream.Position + (sizeof(int) * prefixFieldCount) + gameData.TotalSize);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        WriteBlock(writer, gameData.Header);
        WriteBlock(writer, gameData.Strings);
        writer.Write(gameData.ObjectData.Length);
        foreach (var block in gameData.ObjectData) WriteBlock(writer, block);
        writer.Write(gameData.ContainerData.Length);
        foreach (var block in gameData.ContainerData) WriteBlock(writer, block);
    }

    private static void WriteBlock(BinaryWriter writer, byte[] block)
    {
        writer.Write(block.Length);
        writer.Write(block);
    }
}
