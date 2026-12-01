using System.IO;
using System.Threading.Tasks;
using TaleWorlds.SaveSystem;
using SaveResultWithMessage = TaleWorlds.Library.SaveResultWithMessage;

namespace GameInterface.Services.Heroes;

internal class CoopInMemSaveDriver : InMemDriver, ISaveDriver
{
    public CoopInMemSaveDriver()
    {
    }

    public CoopInMemSaveDriver(byte[] saveData)
    {
        _data = saveData;
    }

    public byte[] Data => _data;

    Task<SaveResultWithMessage> ISaveDriver.Save(string saveName, int version, MetaData metaData, GameData gameData)
    {
        using var stream = new MemoryStream();
        metaData.Add("version", version.ToString());
        metaData.Serialize(stream);

        // Reserve the space vanilla writes in one block, then write the GameData.GetData layout directly into it.
        long lengthPrefixCount = 4L + gameData.ObjectData.Length + gameData.ContainerData.Length;
        stream.SetLength(stream.Position + sizeof(int) * lengthPrefixCount + gameData.TotalSize);
        using var writer = new BinaryWriter(stream);
        WriteBlock(writer, gameData.Header);
        WriteBlock(writer, gameData.Strings);
        writer.Write(gameData.ObjectData.Length);
        foreach (var block in gameData.ObjectData) WriteBlock(writer, block);
        writer.Write(gameData.ContainerData.Length);
        foreach (var block in gameData.ContainerData) WriteBlock(writer, block);

        _data = stream.GetBuffer();
        return Task.FromResult(SaveResultWithMessage.Default);
    }

    private static void WriteBlock(BinaryWriter writer, byte[] block)
    {
        writer.Write(block.Length);
        writer.Write(block);
    }
}
