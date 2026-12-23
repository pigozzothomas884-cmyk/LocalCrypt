using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LocalCrypt;

internal static class ChunkedAesGcmFile
{
    private const int ChunkSize = 64 * 1024;
    private const int HeaderSize = 56;
    private const int RecordOverhead = 28;
    private const int RecordSize = ChunkSize + RecordOverhead;
    private static readonly byte[] MagicV2 = Encoding.ASCII.GetBytes("LCV2");
    private static readonly byte[] MagicV3 = Encoding.ASCII.GetBytes("LCV3");

    public static long GetLength(string path, ReadOnlySpan<byte> key, string? relativePath = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> fileId = stackalloc byte[16];
        try { return ReadHeader(stream, key, fileId, relativePath, out _); }
        finally { CryptographicOperations.ZeroMemory(fileId); }
    }

    public static void CreateEmpty(string path, ReadOnlySpan<byte> key, string? relativePath = null)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Span<byte> fileId = stackalloc byte[16];
        try
        {
            RandomNumberGenerator.Fill(fileId);
            WriteHeader(stream, 0, key, fileId, relativePath is null ? 2 : 3, relativePath);
            stream.Flush(flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileId);
        }
    }

    public static int ReadAt(
        string path,
        ReadOnlySpan<byte> key,
        long offset,
        Span<byte> destination,
        string? relativePath = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> fileId = stackalloc byte[16];
        try
        {
            var length = ReadHeader(stream, key, fileId, relativePath, out var formatVersion);
            if (offset >= length || destination.IsEmpty)
                return 0;

            var bytesRemaining = (int)Math.Min(destination.Length, length - offset);
            var copied = 0;
            var chunkIndex = offset / ChunkSize;
            var inChunkOffset = (int)(offset % ChunkSize);
            while (copied < bytesRemaining)
            {
                byte[] plaintext = new byte[ChunkSize];
                try
                {
                    ReadChunk(stream, chunkIndex, plaintext, key, fileId, formatVersion, relativePath);
                    var count = Math.Min(ChunkSize - inChunkOffset, bytesRemaining - copied);
                    plaintext.AsSpan(inChunkOffset, count).CopyTo(destination.Slice(copied, count));
                    copied += count;
                    chunkIndex++;
                    inChunkOffset = 0;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }

            return copied;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(destination);
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(fileId); }
    }

    public static long WriteAt(
        string path,
        ReadOnlySpan<byte> key,
        long offset,
        ReadOnlySpan<byte> source,
        string? relativePath = null)
    {
        if (offset < 0 || offset > long.MaxValue - source.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (source.IsEmpty)
            return GetLength(path, key, relativePath);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Span<byte> fileId = stackalloc byte[16];
        var previousHeader = new byte[HeaderSize];
        long previousFileLength = 0;
        var headerCaptured = false;
        try
        {
            var oldLength = ReadHeader(stream, key, fileId, relativePath, out var formatVersion);
            previousFileLength = stream.Length;
            ReadPreviousHeader(stream, previousHeader);
            headerCaptured = true;
            var newLength = Math.Max(oldLength, offset + source.Length);
            var oldChunkCount = GetChunkCount(oldLength);
            var lastChunk = (newLength - 1) / ChunkSize;
            var firstWriteChunk = offset / ChunkSize;
            var firstChunkToWrite = Math.Min(firstWriteChunk, oldChunkCount);

            for (long chunkIndex = firstChunkToWrite; chunkIndex <= lastChunk; chunkIndex++)
            {
                byte[] plaintext = new byte[ChunkSize];
                try
                {
                    if (chunkIndex < oldChunkCount)
                        ReadChunk(stream, chunkIndex, plaintext, key, fileId, formatVersion, relativePath);

                    if (chunkIndex >= firstWriteChunk)
                    {
                        var chunkStart = chunkIndex * ChunkSize;
                        var writeStart = Math.Max(offset, chunkStart);
                        var writeEnd = Math.Min(offset + source.Length, chunkStart + ChunkSize);
                        if (writeEnd > writeStart)
                        {
                            var sourceOffset = checked((int)(writeStart - offset));
                            var chunkOffset = checked((int)(writeStart - chunkStart));
                            var count = checked((int)(writeEnd - writeStart));
                            source.Slice(sourceOffset, count).CopyTo(plaintext.AsSpan(chunkOffset, count));
                        }
                    }

                    var validBytes = (int)Math.Min(ChunkSize, newLength - chunkIndex * ChunkSize);
                    if (validBytes < ChunkSize)
                        CryptographicOperations.ZeroMemory(plaintext.AsSpan(validBytes));
                    WriteChunk(stream, chunkIndex, plaintext, key, fileId, formatVersion, relativePath);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }

            WriteHeader(stream, newLength, key, fileId, formatVersion, relativePath);
            stream.SetLength(checked(HeaderSize + GetChunkCount(newLength) * RecordSize));
            stream.Flush(flushToDisk: true);
            return newLength;
        }
        catch
        {
            if (headerCaptured)
                TryRollback(stream, previousHeader, previousFileLength);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileId);
            CryptographicOperations.ZeroMemory(previousHeader);
        }
    }

    public static long SetLength(
        string path,
        ReadOnlySpan<byte> key,
        long newLength,
        string? relativePath = null)
    {
        if (newLength < 0)
            throw new ArgumentOutOfRangeException(nameof(newLength));

        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Span<byte> fileId = stackalloc byte[16];
        var previousHeader = new byte[HeaderSize];
        long previousFileLength = 0;
        var headerCaptured = false;
        try
        {
            var oldLength = ReadHeader(stream, key, fileId, relativePath, out var formatVersion);
            if (oldLength == newLength)
                return newLength;
            previousFileLength = stream.Length;
            ReadPreviousHeader(stream, previousHeader);
            headerCaptured = true;

            var oldChunkCount = GetChunkCount(oldLength);
            var newChunkCount = GetChunkCount(newLength);
            if (newLength < oldLength && newLength > 0 && newLength % ChunkSize != 0)
            {
                var lastChunkIndex = newChunkCount - 1;
                byte[] plaintext = new byte[ChunkSize];
                try
                {
                    ReadChunk(stream, lastChunkIndex, plaintext, key, fileId, formatVersion, relativePath);
                    CryptographicOperations.ZeroMemory(plaintext.AsSpan((int)(newLength % ChunkSize)));
                    WriteChunk(stream, lastChunkIndex, plaintext, key, fileId, formatVersion, relativePath);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            else if (newLength > oldLength && newChunkCount > oldChunkCount)
            {
                for (var index = oldChunkCount; index < newChunkCount; index++)
                {
                    byte[] plaintext = new byte[ChunkSize];
                    try
                    {
                        var validBytes = (int)Math.Min(ChunkSize, newLength - index * ChunkSize);
                        if (validBytes < ChunkSize)
                            CryptographicOperations.ZeroMemory(plaintext.AsSpan(validBytes));
                        WriteChunk(stream, index, plaintext, key, fileId, formatVersion, relativePath);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plaintext);
                    }
                }
            }

            WriteHeader(stream, newLength, key, fileId, formatVersion, relativePath);
            stream.SetLength(checked(HeaderSize + newChunkCount * RecordSize));
            stream.Flush(flushToDisk: true);
            return newLength;
        }
        catch
        {
            if (headerCaptured)
                TryRollback(stream, previousHeader, previousFileLength);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileId);
            CryptographicOperations.ZeroMemory(previousHeader);
        }
    }

    public static void EncryptPlainFile(
        string sourcePath,
        string destinationPath,
        ReadOnlySpan<byte> key,
        string? relativePath = null)
    {
        var length = new FileInfo(sourcePath).Length;
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Span<byte> fileId = stackalloc byte[16];
        try
        {
            RandomNumberGenerator.Fill(fileId);
            var formatVersion = relativePath is null ? 2 : 3;
            WriteHeader(output, length, key, fileId, formatVersion, relativePath);
            long remaining = length;
            long chunkIndex = 0;
            while (remaining > 0)
            {
                byte[] plaintext = new byte[ChunkSize];
                try
                {
                    var toRead = (int)Math.Min(ChunkSize, remaining);
                    input.ReadExactly(plaintext.AsSpan(0, toRead));
                    WriteChunk(output, chunkIndex, plaintext, key, fileId, formatVersion, relativePath);
                    remaining -= toRead;
                    chunkIndex++;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            output.Flush(flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileId);
        }
    }

    public static void RebindPath(
        string sourcePath,
        string destinationPath,
        ReadOnlySpan<byte> key,
        string oldRelativePath,
        string newRelativePath)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Span<byte> fileId = stackalloc byte[16];
        try
        {
            var length = ReadHeader(input, key, fileId, oldRelativePath, out var formatVersion);
            if (formatVersion != 3)
                throw new CryptographicException("Il file non supporta l'associazione autenticata al percorso.");

            WriteHeader(output, length, key, fileId, formatVersion, newRelativePath);
            var chunkCount = GetChunkCount(length);
            for (long chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
            {
                byte[] plaintext = new byte[ChunkSize];
                try
                {
                    ReadChunk(input, chunkIndex, plaintext, key, fileId, formatVersion, oldRelativePath);
                    WriteChunk(output, chunkIndex, plaintext, key, fileId, formatVersion, newRelativePath);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            output.Flush(flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileId);
        }
    }

    public static void CopyAsPathBound(
        string sourcePath,
        string destinationPath,
        ReadOnlySpan<byte> key,
        string relativePath)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Span<byte> sourceFileId = stackalloc byte[16];
        Span<byte> destinationFileId = stackalloc byte[16];
        try
        {
            var length = ReadHeader(input, key, sourceFileId, relativePath, out var sourceVersion);
            RandomNumberGenerator.Fill(destinationFileId);
            WriteHeader(output, length, key, destinationFileId, 3, relativePath);

            var chunkCount = GetChunkCount(length);
            for (long chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
            {
                byte[] plaintext = new byte[ChunkSize];
                try
                {
                    ReadChunk(input, chunkIndex, plaintext, key, sourceFileId, sourceVersion, relativePath);
                    WriteChunk(output, chunkIndex, plaintext, key, destinationFileId, 3, relativePath);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }

            output.Flush(flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sourceFileId);
            CryptographicOperations.ZeroMemory(destinationFileId);
        }
    }

    private static long ReadHeader(
        Stream stream,
        ReadOnlySpan<byte> key,
        Span<byte> fileId,
        string? relativePath,
        out int formatVersion)
    {
        if (stream.Length < HeaderSize)
            throw new CryptographicException("Header del file cifrato incompleto.");

        byte[] header = new byte[HeaderSize];
        byte[] lengthBytes = new byte[sizeof(long)];
        try
        {
            stream.Position = 0;
            stream.ReadExactly(header);
            if (header.AsSpan(0, MagicV2.Length).SequenceEqual(MagicV2))
                formatVersion = 2;
            else if (header.AsSpan(0, MagicV3.Length).SequenceEqual(MagicV3))
                formatVersion = 3;
            else
                throw new CryptographicException("Formato chunked non riconosciuto.");

            header.AsSpan(4, fileId.Length).CopyTo(fileId);
            var associatedData = CreateHeaderAssociatedData(formatVersion, fileId, relativePath);
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(
                    header.AsSpan(20, 12),
                    header.AsSpan(48, 8),
                    header.AsSpan(32, 16),
                    lengthBytes,
                    associatedData);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(associatedData);
            }
            var length = BinaryPrimitives.ReadInt64LittleEndian(lengthBytes);
            if (length < 0)
                throw new CryptographicException("Dimensione del file cifrato non valida.");
            var expectedLength = checked(HeaderSize + GetChunkCount(length) * RecordSize);
            // Byte in eccesso in coda sono ignorati: possono restare dopo una scrittura interrotta.
            if (stream.Length < expectedLength)
                throw new CryptographicException("File cifrato incompleto.");
            return length;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(header);
            CryptographicOperations.ZeroMemory(lengthBytes);
        }
    }

    private static void WriteHeader(
        Stream stream,
        long length,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> fileId,
        int formatVersion,
        string? relativePath)
    {
        byte[] header = new byte[HeaderSize];
        byte[] lengthBytes = new byte[sizeof(long)];
        try
        {
            (formatVersion == 3 ? MagicV3 : MagicV2).CopyTo(header, 0);
            fileId.CopyTo(header.AsSpan(4, 16));
            RandomNumberGenerator.Fill(header.AsSpan(20, 12));
            BinaryPrimitives.WriteInt64LittleEndian(lengthBytes, length);
            var associatedData = CreateHeaderAssociatedData(formatVersion, fileId, relativePath);
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Encrypt(
                    header.AsSpan(20, 12),
                    lengthBytes,
                    header.AsSpan(48, 8),
                    header.AsSpan(32, 16),
                    associatedData);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(associatedData);
            }
            stream.Position = 0;
            stream.Write(header);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(header);
            CryptographicOperations.ZeroMemory(lengthBytes);
        }
    }

    private static void ReadChunk(
        Stream stream,
        long chunkIndex,
        Span<byte> plaintext,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> fileId,
        int formatVersion,
        string? relativePath)
    {
        byte[] record = new byte[RecordSize];
        byte[] associatedData = CreateChunkAssociatedData(fileId, chunkIndex, formatVersion, relativePath);
        try
        {
            stream.Position = checked(HeaderSize + chunkIndex * RecordSize);
            stream.ReadExactly(record);
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(
                record.AsSpan(0, 12),
                record.AsSpan(28),
                record.AsSpan(12, 16),
                plaintext,
                associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    private static void WriteChunk(
        Stream stream,
        long chunkIndex,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> fileId,
        int formatVersion,
        string? relativePath)
    {
        byte[] record = new byte[RecordSize];
        byte[] associatedData = CreateChunkAssociatedData(fileId, chunkIndex, formatVersion, relativePath);
        try
        {
            RandomNumberGenerator.Fill(record.AsSpan(0, 12));
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(
                record.AsSpan(0, 12),
                plaintext,
                record.AsSpan(28),
                record.AsSpan(12, 16),
                associatedData);
            stream.Position = checked(HeaderSize + chunkIndex * RecordSize);
            stream.Write(record);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    private static void ReadPreviousHeader(Stream stream, byte[] destination)
    {
        stream.Position = 0;
        stream.ReadExactly(destination);
    }

    private static void TryRollback(FileStream stream, byte[] previousHeader, long previousFileLength)
    {
        try
        {
            if (stream.Length > previousFileLength)
                stream.SetLength(previousFileLength);
            stream.Position = 0;
            stream.Write(previousHeader);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            // Il rollback è un tentativo: con disco pieno o rimosso può non riuscire.
        }
    }

    private static long GetChunkCount(long length) =>
        length / ChunkSize + (length % ChunkSize == 0 ? 0 : 1);

    private static byte[] CreateHeaderAssociatedData(
        int formatVersion,
        ReadOnlySpan<byte> fileId,
        string? relativePath)
    {
        var magic = formatVersion == 3 ? MagicV3 : MagicV2;
        var pathHash = CreatePathHash(formatVersion, relativePath);
        try
        {
            var associatedData = new byte[magic.Length + fileId.Length + pathHash.Length];
            magic.CopyTo(associatedData, 0);
            fileId.CopyTo(associatedData.AsSpan(magic.Length));
            pathHash.CopyTo(associatedData, magic.Length + fileId.Length);
            return associatedData;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pathHash);
        }
    }

    private static byte[] CreateChunkAssociatedData(
        ReadOnlySpan<byte> fileId,
        long chunkIndex,
        int formatVersion,
        string? relativePath)
    {
        var pathHash = CreatePathHash(formatVersion, relativePath);
        try
        {
            var associatedData = new byte[fileId.Length + sizeof(long) + pathHash.Length];
            fileId.CopyTo(associatedData);
            BinaryPrimitives.WriteInt64LittleEndian(associatedData.AsSpan(fileId.Length), chunkIndex);
            pathHash.CopyTo(associatedData, fileId.Length + sizeof(long));
            return associatedData;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pathHash);
        }
    }

    private static byte[] CreatePathHash(int formatVersion, string? relativePath)
    {
        if (formatVersion < 3)
            return Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new CryptographicException("Il percorso è richiesto per il formato autenticato.");

        var normalizedPath = VaultCrypto.NormalizeRelativePath(relativePath);
        var pathBytes = Encoding.UTF8.GetBytes(normalizedPath);
        try
        {
            return SHA256.HashData(pathBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pathBytes);
        }
    }
}
