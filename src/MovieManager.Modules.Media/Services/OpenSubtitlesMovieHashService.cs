using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Calculates the OpenSubtitles 64-bit movie hash using the first and last 64 KiB
/// plus the file length. This is a fingerprint, not a cryptographic integrity hash.
/// </summary>
public sealed class OpenSubtitlesMovieHashService
{
    public const int ChunkSize = 64 * 1024;

    public async Task<OpenSubtitlesMovieHash?> CalculateAsync(
        string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A media file path is required.", nameof(filePath));
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Media file was not found.", filePath);

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
            FileShare.Read, ChunkSize, FileOptions.Asynchronous | FileOptions.RandomAccess);
        var length = stream.Length;
        if (length < 2L * ChunkSize) return null;

        var buffer = new byte[ChunkSize];
        ulong hash = unchecked((ulong)length);

        stream.Position = 0;
        await ReadExactlyAsync(stream, buffer, ct);
        hash = AddChunk(hash, buffer);

        stream.Position = length - ChunkSize;
        await ReadExactlyAsync(stream, buffer, ct);
        hash = AddChunk(hash, buffer);

        return new OpenSubtitlesMovieHash(hash.ToString("x16"), length);
    }

    private static ulong AddChunk(ulong hash, byte[] buffer)
    {
        for (var offset = 0; offset < buffer.Length; offset += sizeof(ulong))
        {
            var value = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(offset, sizeof(ulong)));
            hash = unchecked(hash + value);
        }
        return hash;
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) throw new EndOfStreamException("Media file changed while its hash was being calculated.");
            offset += read;
        }
    }
}

public sealed record OpenSubtitlesMovieHash(string Value, long FileSizeBytes);
