using System.Security.Cryptography;
using LocalCrypt;
using Xunit;

namespace LocalCrypt.Tests;

public sealed class ChunkedAesGcmFileTests
{
    [Fact]
    public void RandomWritesAndLengthChangesRoundTripWithoutPlaintextFiles()
    {
        var root = CreateTestDirectory();
        var path = Path.Combine(root, "encrypted.lc");
        var key = RandomNumberGenerator.GetBytes(32);
        var original = RandomNumberGenerator.GetBytes(140_000);
        var replacement = new byte[] { 0xD1, 0xE2, 0xF3, 0x04 };
        try
        {
            ChunkedAesGcmFile.CreateEmpty(path, key);
            Assert.Equal(original.Length, ChunkedAesGcmFile.WriteAt(path, key, 0, original));
            ChunkedAesGcmFile.WriteAt(path, key, 65_534, replacement);

            var actual = new byte[original.Length];
            Assert.Equal(actual.Length, ChunkedAesGcmFile.ReadAt(path, key, 0, actual));
            replacement.CopyTo(original, 65_534);
            Assert.Equal(original, actual);

            ChunkedAesGcmFile.SetLength(path, key, 13);
            ChunkedAesGcmFile.SetLength(path, key, 140_010);
            var extended = new byte[140_010];
            Assert.Equal(extended.Length, ChunkedAesGcmFile.ReadAt(path, key, 0, extended));
            Assert.Equal(original.AsSpan(0, 13).ToArray(), extended.AsSpan(0, 13).ToArray());
            Assert.All(extended.AsSpan(13).ToArray(), value => Assert.Equal((byte)0, value));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(original);
            CryptographicOperations.ZeroMemory(replacement);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TamperedChunkIsRejectedBeforePlaintextIsReturned()
    {
        var root = CreateTestDirectory();
        var path = Path.Combine(root, "encrypted.lc");
        var key = RandomNumberGenerator.GetBytes(32);
        var source = RandomNumberGenerator.GetBytes(65_536 + 128);
        var output = new byte[source.Length];
        try
        {
            ChunkedAesGcmFile.CreateEmpty(path, key);
            ChunkedAesGcmFile.WriteAt(path, key, 0, source);

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                stream.Position = 56 + (65_536 + 28) + 12 + 16 + 7;
                var originalByte = stream.ReadByte();
                stream.Position--;
                stream.WriteByte((byte)(originalByte ^ 0x80));
            }

            Assert.ThrowsAny<CryptographicException>(() =>
                ChunkedAesGcmFile.ReadAt(path, key, 0, output));
            Assert.All(output, value => Assert.Equal((byte)0, value));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(source);
            CryptographicOperations.ZeroMemory(output);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PathBoundFormatRejectsEntrySubstitutionAndCanBeReboundOnRename()
    {
        var root = CreateTestDirectory();
        var originalPath = Path.Combine(root, "first.lc");
        var substitutedPath = Path.Combine(root, "substituted.lc");
        var reboundPath = Path.Combine(root, "rebound.lc");
        var key = RandomNumberGenerator.GetBytes(32);
        var source = RandomNumberGenerator.GetBytes(8192);
        var output = new byte[source.Length];
        try
        {
            ChunkedAesGcmFile.CreateEmpty(originalPath, key, "folder\\first.bin");
            ChunkedAesGcmFile.WriteAt(originalPath, key, 0, source, "folder\\first.bin");
            File.Copy(originalPath, substitutedPath);

            Assert.ThrowsAny<CryptographicException>(() =>
                ChunkedAesGcmFile.ReadAt(substitutedPath, key, 0, output, "folder\\second.bin"));
            Assert.All(output, value => Assert.Equal((byte)0, value));

            ChunkedAesGcmFile.RebindPath(
                originalPath,
                reboundPath,
                key,
                "folder\\first.bin",
                "folder\\renamed.bin");
            Assert.Equal(source.Length, ChunkedAesGcmFile.ReadAt(
                reboundPath,
                key,
                0,
                output,
                "folder\\renamed.bin"));
            Assert.Equal(source, output);
            Assert.ThrowsAny<CryptographicException>(() =>
                ChunkedAesGcmFile.ReadAt(reboundPath, key, 0, output, "folder\\first.bin"));
            Assert.All(output, value => Assert.Equal((byte)0, value));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(source);
            CryptographicOperations.ZeroMemory(output);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NewlyCreatedVaultUsesPathBoundFormatForExistingFiles()
    {
        var root = CreateTestDirectory();
        var plainPath = Path.Combine(root, "first.txt");
        var password = System.Text.Encoding.UTF8.GetBytes("test password");
        var plaintext = RandomNumberGenerator.GetBytes(3072);
        byte[]? masterKey = null;
        try
        {
            File.WriteAllBytes(plainPath, plaintext);
            VaultCrypto.CreateVault(root, "test", password, enableTpm: false);
            Assert.Equal(3, VaultCrypto.ReadMetadata(root).FormatVersion);

            masterKey = VaultCrypto.UnlockMasterKey(root, password, isRecoveryKey: false);
            VaultCrypto.EncryptExistingFolderInPlace(root, masterKey, formatVersion: 3);

            var encryptedPath = Assert.Single(Directory.GetFiles(root, "*.lc"));
            Assert.Equal("first.txt", VaultCrypto.DecodeEntryPath(encryptedPath, masterKey));
            var decrypted = new byte[plaintext.Length];
            try
            {
                Assert.Equal(plaintext.Length, ChunkedAesGcmFile.ReadAt(
                    encryptedPath,
                    masterKey,
                    0,
                    decrypted,
                    "first.txt"));
                Assert.Equal(plaintext, decrypted);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decrypted);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            CryptographicOperations.ZeroMemory(plaintext);
            if (masterKey is not null)
                CryptographicOperations.ZeroMemory(masterKey);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void VaultCreationCreatesMissingParentAndTargetDirectories()
    {
        var root = CreateTestDirectory();
        var vaultPath = Path.Combine(root, "LocalCrypt", "Nuovo volume");
        var password = System.Text.Encoding.UTF8.GetBytes("test password");
        try
        {
            Assert.False(Directory.Exists(Path.GetDirectoryName(vaultPath)!));

            VaultCrypto.CreateVault(vaultPath, "Nuovo volume", password, enableTpm: false);

            Assert.True(VaultCrypto.IsVault(vaultPath));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RecoveryPasswordChangeRotatesRecoveryKeyAndInvalidatesPreviousCredentials()
    {
        var root = CreateTestDirectory();
        var oldPassword = System.Text.Encoding.UTF8.GetBytes("old password");
        var newPassword = System.Text.Encoding.UTF8.GetBytes("new password");
        var oldRecoveryBytes = Array.Empty<byte>();
        byte[]? oldMasterKey = null;
        byte[]? newMasterKey = null;
        byte[]? newRecoveryBytes = null;
        try
        {
            var oldRecoveryKey = VaultCrypto.CreateVault(root, "test", oldPassword, enableTpm: false);
            oldRecoveryBytes = System.Text.Encoding.UTF8.GetBytes(oldRecoveryKey);
            oldMasterKey = VaultCrypto.UnlockMasterKey(root, oldPassword, isRecoveryKey: false);
            var newRecoveryKey = VaultCrypto.ResetPasswordWithRecovery(root, oldRecoveryBytes, newPassword);
            newRecoveryBytes = System.Text.Encoding.UTF8.GetBytes(newRecoveryKey);

            Assert.NotEqual(oldRecoveryKey, newRecoveryKey);
            Assert.ThrowsAny<CryptographicException>(() =>
                VaultCrypto.UnlockMasterKey(root, oldPassword, isRecoveryKey: false));
            Assert.ThrowsAny<CryptographicException>(() =>
                VaultCrypto.UnlockMasterKey(root, oldRecoveryBytes, isRecoveryKey: true));

            newMasterKey = VaultCrypto.UnlockMasterKey(root, newPassword, isRecoveryKey: false);
            Assert.Equal(oldMasterKey, newMasterKey);
            var masterKeyWithNewRecovery = VaultCrypto.UnlockMasterKey(root, newRecoveryBytes, isRecoveryKey: true);
            try
            {
                Assert.Equal(oldMasterKey, masterKeyWithNewRecovery);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(masterKeyWithNewRecovery);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(oldPassword);
            CryptographicOperations.ZeroMemory(newPassword);
            CryptographicOperations.ZeroMemory(oldRecoveryBytes);
            if (newRecoveryBytes is not null)
                CryptographicOperations.ZeroMemory(newRecoveryBytes);
            if (oldMasterKey is not null)
                CryptographicOperations.ZeroMemory(oldMasterKey);
            if (newMasterKey is not null)
                CryptographicOperations.ZeroMemory(newMasterKey);
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LegacyMigrationCreatesAnIndependentPathBoundCopy(int legacyVersion)
    {
        var root = CreateTestDirectory();
        var sourceRoot = Path.Combine(root, "legacy");
        Directory.CreateDirectory(sourceRoot);
        var password = System.Text.Encoding.UTF8.GetBytes("migration test password");
        var plaintext = RandomNumberGenerator.GetBytes(18_000);
        byte[]? masterKey = null;
        byte[]? originalEncrypted = null;
        try
        {
            VaultCrypto.CreateVault(sourceRoot, "legacy", password, enableTpm: false);
            var metadata = VaultCrypto.ReadMetadata(sourceRoot);
            metadata.FormatVersion = legacyVersion;
            File.WriteAllText(
                Path.Combine(sourceRoot, VaultCrypto.MetaFileName),
                System.Text.Json.JsonSerializer.Serialize(metadata));
            masterKey = VaultCrypto.UnlockMasterKey(sourceRoot, password, isRecoveryKey: false);

            var relativePath = "docs\\report.bin";
            var sourceEntry = VaultCrypto.GetEncryptedEntryPath(
                sourceRoot,
                relativePath,
                masterKey,
                isDirectory: false);
            if (legacyVersion == 1)
            {
                var encrypted = VaultCrypto.EncryptBytes(plaintext, masterKey);
                try { File.WriteAllBytes(sourceEntry, encrypted); }
                finally { CryptographicOperations.ZeroMemory(encrypted); }
            }
            else
            {
                ChunkedAesGcmFile.CreateEmpty(sourceEntry, masterKey);
                ChunkedAesGcmFile.WriteAt(sourceEntry, masterKey, 0, plaintext);
            }
            originalEncrypted = File.ReadAllBytes(sourceEntry);

            var destinationRoot = VaultCrypto.CreateV3Copy(sourceRoot, root, masterKey);
            Assert.NotEqual(sourceRoot, destinationRoot);
            Assert.Equal(legacyVersion, VaultCrypto.ReadMetadata(sourceRoot).FormatVersion);
            Assert.Equal(3, VaultCrypto.ReadMetadata(destinationRoot).FormatVersion);

            var migratedEntry = Assert.Single(Directory.GetFiles(destinationRoot, "*.lc"));
            Assert.Equal(originalEncrypted, File.ReadAllBytes(sourceEntry));
            Assert.Equal(relativePath, VaultCrypto.DecodeEntryPath(migratedEntry, masterKey));

            var restored = new byte[plaintext.Length];
            try
            {
                Assert.Equal(plaintext.Length, ChunkedAesGcmFile.ReadAt(
                    migratedEntry,
                    masterKey,
                    0,
                    restored,
                    relativePath));
                Assert.Equal(plaintext, restored);
                Assert.ThrowsAny<CryptographicException>(() =>
                    ChunkedAesGcmFile.ReadAt(migratedEntry, masterKey, 0, restored, "docs\\other.bin"));
                Assert.All(restored, value => Assert.Equal((byte)0, value));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(restored);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            CryptographicOperations.ZeroMemory(plaintext);
            if (masterKey is not null)
                CryptographicOperations.ZeroMemory(masterKey);
            if (originalEncrypted is not null)
                CryptographicOperations.ZeroMemory(originalEncrypted);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LegacyWholeFileEnvelopeRemainsReadableAndAuthenticated()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var source = RandomNumberGenerator.GetBytes(257);
        byte[]? encrypted = null;
        byte[]? decrypted = null;
        try
        {
            encrypted = VaultCrypto.EncryptBytes(source, key);
            decrypted = VaultCrypto.DecryptBytes(encrypted, key);
            Assert.Equal(source, decrypted);

            encrypted[^1] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => VaultCrypto.DecryptBytes(encrypted, key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(source);
            if (encrypted is not null)
                CryptographicOperations.ZeroMemory(encrypted);
            if (decrypted is not null)
                CryptographicOperations.ZeroMemory(decrypted);
        }
    }

    [Fact]
    public void SecureKeyBufferUnprotectsOnlyForTheScopedOperation()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var buffer = new SecureKeyBuffer(key);
        try
        {
            Assert.True(buffer.Use(clearKey => CryptographicOperations.FixedTimeEquals(clearKey, key)));
        }
        finally
        {
            buffer.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }

        Assert.Throws<ObjectDisposedException>(() => buffer.Use(clearKey => clearKey.Length));
    }

    private static string CreateTestDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "LocalCrypt.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
