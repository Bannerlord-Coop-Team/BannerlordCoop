using System;
using System.Threading.Tasks;
using GameInterface.Services.Heroes;
using TaleWorlds.SaveSystem;
using Xunit;

namespace GameInterface.Tests.Services.Save;

/// <summary>Checks join snapshots against the installed vanilla in-memory save driver.</summary>
public class CoopInMemSaveDriverTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(65537)]
    public async Task Save_ProducesVanillaTransferBytes(int blockSize)
    {
        var block = new byte[blockSize];
        new Random(19).NextBytes(block);
        var game = new GameData(new byte[] { 1, 2 }, new byte[] { 3 },
            new[] { Array.Empty<byte>(), block }, new[] { new byte[] { 4, 5, 6 } });
        var vanilla = new CoopInMemSaveDriver();
        var transfer = new CoopInMemSaveDriver();

        await ((InMemDriver)vanilla).Save("reference", 17, new MetaData(), game);
        await ((ISaveDriver)transfer).Save("transfer", 17, new MetaData(), game);

        Assert.Equal(vanilla.Data, transfer.Data);
    }
}
