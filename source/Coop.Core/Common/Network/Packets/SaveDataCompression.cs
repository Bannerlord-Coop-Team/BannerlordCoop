using ProtoBuf;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Coop.Core.Common.Network.Packets;

/// <summary>
/// Deflate compression for the campaign save and the larger session data sent during join.
/// </summary>
/// <remarks>
/// The raw save is tens of MB and LiteNetLib fragments it into MTU-sized reliable packets that drain
/// through a small fixed in-flight window — transfer time (and the joining peer's queue depth) scale
/// linearly with size, so compressing 2-4x shortens every join by the same factor.
/// </remarks>
public static class SaveDataCompression
{
    // Compression runs on the poll thread, so a slower level holds up every other player's messages for longer.
    private const CompressionLevel Level = CompressionLevel.Fastest;

    internal static (Queue<byte[]> Chunks, int CompressedSize) CompressChunks(byte[] data, int chunkSize)
    {
        using var output = new ChunkWriteStream(chunkSize);
        using (var deflate = new DeflateStream(output, Level, leaveOpen: true))
        {
            deflate.Write(data, 0, data.Length);
        }
        return (output.Complete(), checked((int)output.Length));
    }

    public static byte[] Decompress(byte[] compressedData, int uncompressedSize)
    {
        using var input = new MemoryStream(compressedData);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        var data = new byte[uncompressedSize];
        int read = 0;
        int count;
        while (read < uncompressedSize && (count = deflate.Read(data, read, uncompressedSize - read)) > 0)
        {
            read += count;
        }

        if (read != uncompressedSize || deflate.ReadByte() != -1)
        {
            throw new InvalidDataException($"The decompressed save doesn't match the announced {uncompressedSize} bytes");
        }

        return data;
    }

    internal static byte[] Compress<T>(T value)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, Level, leaveOpen: true))
        {
            Serializer.Serialize(deflate, value);
        }
        return output.ToArray();
    }

    internal static T Decompress<T>(byte[] compressedValue)
    {
        using var input = new MemoryStream(compressedValue);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        return Serializer.Deserialize<T>(deflate);
    }

    /// <summary>Collects Deflate output directly into independently owned chunks.</summary>
    private sealed class ChunkWriteStream : Stream
    {
        private readonly int chunkSize;
        private readonly Queue<byte[]> chunks = new Queue<byte[]>();
        private byte[] chunk;
        private int chunkOffset;
        private long length;

        public ChunkWriteStream(int chunkSize)
        {
            this.chunkSize = chunkSize;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => length;
        public override long Position
        {
            get => length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            length += count;
            while (count > 0)
            {
                chunk ??= new byte[chunkSize];
                int copied = Math.Min(count, chunk.Length - chunkOffset);
                Buffer.BlockCopy(buffer, offset, chunk, chunkOffset, copied);
                offset += copied;
                count -= copied;
                chunkOffset += copied;

                if (chunkOffset == chunk.Length)
                {
                    chunks.Enqueue(chunk);
                    chunk = null;
                    chunkOffset = 0;
                }
            }
        }

        public Queue<byte[]> Complete()
        {
            if (chunk != null)
            {
                Array.Resize(ref chunk, chunkOffset);
                chunks.Enqueue(chunk);
                chunk = null;
            }
            return chunks;
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
