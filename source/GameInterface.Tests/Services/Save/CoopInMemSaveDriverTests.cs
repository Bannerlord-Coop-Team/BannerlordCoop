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
    [InlineData(0)] // The backing array has spare capacity.
    [InlineData(65537)] // The backing array grows to the exact save length.
    public async Task Save_ProducesVanillaTransferBytes(int blockSize)
    {
        var block = new byte[blockSize];
        new Random(19).NextBytes(block);
        var game = new GameData(new byte[] { 1, 2 }, new byte[] { 3 },
            new[] { Array.Empty<byte>(), block }, new[] { new byte[] { 4, 5, 6 } });
        var vanilla = new InMemDriver();
        var transfer = new CoopInMemSaveDriver();

        await vanilla.Save("reference", 17, new MetaData(), game);
        await ((ISaveDriver)transfer).Save("transfer", 17, new MetaData(), game);

        Assert.Equal(vanilla._data, transfer.Data);
    }
}
