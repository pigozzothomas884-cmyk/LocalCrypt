using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalCrypt
{
    public class VaultMetadata
    {
        public int FormatVersion { get; set; } = 1;
        public string VaultName { get; set; } = "Disco Cifrato";
        public string SaltPasswordB64 { get; set; } = "";
        public string WrappedKeyPasswordB64 { get; set; } = "";
        public string SaltRecoveryB64 { get; set; } = "";
        public string WrappedKeyRecoveryB64 { get; set; } = "";
        public string? TpmKeyName { get; set; }
        public string? TpmWrappedMasterKeyB64 { get; set; }
        public string? KeyCredentialName { get; set; }
    }

    public static class VaultCrypto
    {
        private const int Iterations = 600_000;
        public const string MetaFileName = ".localcrypt";

        public static bool IsVault(string folderPath) =>
            Directory.Exists(folderPath) && File.Exists(Path.Combine(folderPath, MetaFileName));

        public static string GetVaultName(string folderPath)
        {
            try
            {
                string metaPath = Path.Combine(folderPath, MetaFileName);
                var meta = JsonSerializer.Deserialize<VaultMetadata>(File.ReadAllText(metaPath));
                return string.IsNullOrWhiteSpace(meta?.VaultName) ? Path.GetFileName(folderPath) : meta.VaultName;
            }
            catch
            {
                return Path.GetFileName(folderPath);
            }
        }

        public static bool HasTpmWrapper(string folderPath)
        {
            var meta = ReadMetadata(folderPath);
            return !string.IsNullOrWhiteSpace(meta.TpmKeyName)
                && !string.IsNullOrWhiteSpace(meta.TpmWrappedMasterKeyB64);
        }

        public static VaultMetadata ReadMetadata(string folderPath)
        {
            var metadata = JsonSerializer.Deserialize<VaultMetadata>(
                File.ReadAllText(Path.Combine(folderPath, MetaFileName)));
            return metadata ?? throw new InvalidDataException("Metadati del vault non validi.");
        }

        public static string GenerateRecoveryKey()
        {
            byte[] raw = RandomNumberGenerator.GetBytes(24);
            try
            {
                string hex = Convert.ToHexString(raw);
                var sb = new StringBuilder();
                for (int i = 0; i < hex.Length; i += 6)
                {
                    if (i > 0) sb.Append('-');
                    sb.Append(hex.Substring(i, 6));
                }
                return sb.ToString();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(raw);
            }
        }

        private static byte[] DeriveKey(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> salt) =>
            Rfc2898DeriveBytes.Pbkdf2(
                secret,
                salt,
                Iterations,
                HashAlgorithmName.SHA512,
                32);

        private static byte[] EncryptWithSecret(
            ReadOnlySpan<byte> plain,
            ReadOnlySpan<byte> secret,
            ReadOnlySpan<byte> salt)
        {
            var derivedKey = DeriveKey(secret, salt);
            try
            {
                return EncryptBytes(plain, derivedKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(derivedKey);
            }
        }

        public static byte[] EncryptBytes(ReadOnlySpan<byte> plain, ReadOnlySpan<byte> key)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Encrypt(nonce, plain, cipher, tag);

                byte[] result = new byte[12 + 16 + cipher.Length];
                Buffer.BlockCopy(nonce, 0, result, 0, 12);
                Buffer.BlockCopy(tag, 0, result, 12, 16);
                Buffer.BlockCopy(cipher, 0, result, 28, cipher.Length);
                return result;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(nonce);
                CryptographicOperations.ZeroMemory(tag);
                CryptographicOperations.ZeroMemory(cipher);
            }
        }

        public static byte[] DecryptBytes(ReadOnlySpan<byte> blob, ReadOnlySpan<byte> key)
        {
            if (blob.Length < 28)
                throw new CryptographicException("File cifrato corrotto.");

            var nonce = blob[..12];
            var tag = blob[12..28];
            var cipher = blob[28..];
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(key, 16);
            try
            {
                aes.Decrypt(nonce, cipher, tag, plain);
                return plain;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(plain);
                throw;
            }
        }

        private static string ToBase64Url(byte[] data) =>
            Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

        private static byte[] FromBase64Url(string b64Url)
        {
            string b64 = b64Url.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }
            return Convert.FromBase64String(b64);
        }

        public static string CreateVault(
            string encryptedFolder,
            string diskName,
            ReadOnlySpan<byte> password,
            bool enableTpm,
            string? keyCredentialName = null,
            bool encryptExistingItems = false)
        {
            Directory.CreateDirectory(encryptedFolder);
            byte[] masterKey = RandomNumberGenerator.GetBytes(32);
            string recoveryKey = GenerateRecoveryKey();
            byte[] saltPwd = RandomNumberGenerator.GetBytes(16);
            byte[] saltRec = RandomNumberGenerator.GetBytes(16);
            byte[] recoveryBytes = Encoding.UTF8.GetBytes(recoveryKey);
            try
            {
                var meta = new VaultMetadata
                {
                    FormatVersion = 3,
                    VaultName = string.IsNullOrWhiteSpace(diskName) ? Path.GetFileName(encryptedFolder) : diskName.Trim(),
                    SaltPasswordB64 = Convert.ToBase64String(saltPwd),
                    WrappedKeyPasswordB64 = Convert.ToBase64String(EncryptWithSecret(masterKey, password, saltPwd)),
                    SaltRecoveryB64 = Convert.ToBase64String(saltRec),
                    WrappedKeyRecoveryB64 = Convert.ToBase64String(EncryptWithSecret(masterKey, recoveryBytes, saltRec))
                };

                if (enableTpm)
                {
                    var wrapped = TpmKeyService.CreateWrapper(masterKey);
                    meta.TpmKeyName = wrapped.KeyName;
                    meta.TpmWrappedMasterKeyB64 = wrapped.WrappedKey;
                    meta.KeyCredentialName = keyCredentialName;
                }

                var hadEncryptedEntries = encryptExistingItems && HasEncryptedEntries(encryptedFolder);
                WriteMetadataAtomic(encryptedFolder, meta);

                if (encryptExistingItems)
                {
                    try
                    {
                        EncryptExistingFolderInPlace(encryptedFolder, masterKey, formatVersion: 3);
                    }
                    catch
                    {
                        // Se nessun file è stato cifrato, la cartella è tornata come prima:
                        // togli il metadata, così non risulta un vault a metà.
                        if (!hadEncryptedEntries && !HasEncryptedEntries(encryptedFolder))
                        {
                            try
                            {
                                var metaPath = Path.Combine(encryptedFolder, MetaFileName);
                                if (File.Exists(metaPath))
                                    File.Delete(metaPath);
                            }
                            catch
                            {
                                // Il metadata resta: i file cifrati ci sono già.
                            }
                        }
                        throw;
                    }
                }

                return recoveryKey;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(masterKey);
                CryptographicOperations.ZeroMemory(saltPwd);
                CryptographicOperations.ZeroMemory(saltRec);
                CryptographicOperations.ZeroMemory(recoveryBytes);
            }
        }

        private static bool HasEncryptedEntries(string folder) =>
            Directory.EnumerateFiles(folder, "*.lc", SearchOption.TopDirectoryOnly).Any()
            || Directory.EnumerateFiles(folder, "*.lcd", SearchOption.TopDirectoryOnly).Any();

        private static void WriteMetadataAtomic(string folder, VaultMetadata meta)
        {
            var metaPath = Path.Combine(folder, MetaFileName);
            var temporaryPath = metaPath + ".tmp";
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.Create,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, meta, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, metaPath, overwrite: true);
        }

        public static byte[] UnlockMasterKey(string encryptedFolder, ReadOnlySpan<byte> secret, bool isRecoveryKey)
        {
            string metaPath = Path.Combine(encryptedFolder, MetaFileName);
            var meta = JsonSerializer.Deserialize<VaultMetadata>(File.ReadAllText(metaPath))
                       ?? throw new InvalidOperationException("Metadati non validi.");

            byte[] salt = Convert.FromBase64String(isRecoveryKey ? meta.SaltRecoveryB64 : meta.SaltPasswordB64);
            byte[] wrapped = Convert.FromBase64String(isRecoveryKey ? meta.WrappedKeyRecoveryB64 : meta.WrappedKeyPasswordB64);
            byte[] derivedKey = DeriveKey(secret, salt);
            try
            {
                return DecryptBytes(wrapped, derivedKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(salt);
                CryptographicOperations.ZeroMemory(wrapped);
                CryptographicOperations.ZeroMemory(derivedKey);
            }
        }

        public static byte[] UnlockMasterKeyWithTpm(string encryptedFolder)
        {
            string metaPath = Path.Combine(encryptedFolder, MetaFileName);
            var meta = JsonSerializer.Deserialize<VaultMetadata>(File.ReadAllText(metaPath))
                       ?? throw new InvalidOperationException("Metadati non validi.");
            if (string.IsNullOrWhiteSpace(meta.TpmKeyName)
                || string.IsNullOrWhiteSpace(meta.TpmWrappedMasterKeyB64))
            {
                throw new InvalidOperationException("Questo vault non ha una chiave TPM configurata.");
            }

            return TpmKeyService.Unwrap(meta.TpmKeyName, meta.TpmWrappedMasterKeyB64);
        }

        public static string ResetPasswordWithRecovery(
            string encryptedFolder,
            ReadOnlySpan<byte> recoveryKey,
            ReadOnlySpan<byte> newPassword)
        {
            byte[] masterKey = UnlockMasterKey(encryptedFolder, recoveryKey, isRecoveryKey: true);
            byte[] passwordSalt = Array.Empty<byte>();
            byte[] recoverySalt = Array.Empty<byte>();
            byte[] recoveryBytes = Array.Empty<byte>();
            string newRecoveryKey = "";
            try
            {
                passwordSalt = RandomNumberGenerator.GetBytes(16);
                recoverySalt = RandomNumberGenerator.GetBytes(16);
                newRecoveryKey = GenerateRecoveryKey();
                recoveryBytes = Encoding.UTF8.GetBytes(newRecoveryKey);

                string metaPath = Path.Combine(encryptedFolder, MetaFileName);
                var meta = ReadMetadata(encryptedFolder);
                byte[] wrappedPassword = Array.Empty<byte>();
                byte[] wrappedRecoveryKey = Array.Empty<byte>();
                try
                {
                    wrappedPassword = EncryptWithSecret(masterKey, newPassword, passwordSalt);
                    wrappedRecoveryKey = EncryptWithSecret(masterKey, recoveryBytes, recoverySalt);
                    meta.SaltPasswordB64 = Convert.ToBase64String(passwordSalt);
                    meta.WrappedKeyPasswordB64 = Convert.ToBase64String(wrappedPassword);
                    meta.SaltRecoveryB64 = Convert.ToBase64String(recoverySalt);
                    meta.WrappedKeyRecoveryB64 = Convert.ToBase64String(wrappedRecoveryKey);

                    var temporaryPath = metaPath + ".tmp";
                    using (var stream = new FileStream(
                               temporaryPath,
                               FileMode.Create,
                               FileAccess.Write,
                               FileShare.None,
                               4096,
                               FileOptions.WriteThrough))
                    {
                        JsonSerializer.Serialize(stream, meta, new JsonSerializerOptions { WriteIndented = true });
                        stream.Flush(flushToDisk: true);
                    }

                    if (File.Exists(metaPath))
                        File.Replace(temporaryPath, metaPath, destinationBackupFileName: null);
                    else
                        File.Move(temporaryPath, metaPath);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(wrappedPassword);
                    CryptographicOperations.ZeroMemory(wrappedRecoveryKey);
                }

                return newRecoveryKey;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(masterKey);
                CryptographicOperations.ZeroMemory(passwordSalt);
                CryptographicOperations.ZeroMemory(recoverySalt);
                CryptographicOperations.ZeroMemory(recoveryBytes);
            }
        }

        internal static string CreateV3Copy(
            string sourceFolder,
            string destinationParent,
            ReadOnlySpan<byte> masterKey)
        {
            var sourceRoot = Path.GetFullPath(sourceFolder);
            var parentRoot = Path.GetFullPath(destinationParent);
            if (!Directory.Exists(sourceRoot) || !Directory.Exists(parentRoot))
                throw new DirectoryNotFoundException("La cartella del vault o la destinazione non esiste.");

            var metadata = ReadMetadata(sourceRoot);
            if (metadata.FormatVersion is not (1 or 2))
                throw new InvalidOperationException("La migrazione è disponibile solo per vault legacy v1/v2.");

            var destinationRoot = Path.Combine(
                parentRoot,
                Path.GetFileName(sourceRoot) + "-LocalCrypt-v3-" + Guid.NewGuid().ToString("N"));
            if (IsSameOrDescendantPath(sourceRoot, destinationRoot))
                throw new InvalidOperationException("La copia di destinazione non può trovarsi dentro il vault originale.");

            var sourceEntries = Directory.EnumerateFiles(sourceRoot, "*.lc", SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(sourceRoot, "*.lcd", SearchOption.TopDirectoryOnly))
                .ToArray();
            var decodedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Directory.CreateDirectory(destinationRoot);

            try
            {
                foreach (var sourcePath in sourceEntries)
                {
                    var isDirectory = sourcePath.EndsWith(".lcd", StringComparison.OrdinalIgnoreCase);
                    var relativePath = DecodeEntryPath(sourcePath, masterKey);
                    if (!decodedPaths.Add(relativePath))
                        throw new CryptographicException("Il vault contiene percorsi duplicati.");

                    var destinationPath = Path.Combine(destinationRoot, Path.GetFileName(sourcePath));
                    if (isDirectory)
                    {
                        File.WriteAllBytes(destinationPath, Array.Empty<byte>());
                    }
                    else if (metadata.FormatVersion == 1)
                    {
                        var encrypted = File.ReadAllBytes(sourcePath);
                        byte[]? plaintext = null;
                        try
                        {
                            plaintext = DecryptBytes(encrypted, masterKey);
                            ChunkedAesGcmFile.CreateEmpty(destinationPath, masterKey, relativePath);
                            if (plaintext.Length > 0)
                                ChunkedAesGcmFile.WriteAt(destinationPath, masterKey, 0, plaintext, relativePath);
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(encrypted);
                            if (plaintext is not null)
                                CryptographicOperations.ZeroMemory(plaintext);
                        }
                    }
                    else
                    {
                        ChunkedAesGcmFile.CopyAsPathBound(
                            sourcePath,
                            destinationPath,
                            masterKey,
                            relativePath);
                    }

                    File.SetLastWriteTimeUtc(destinationPath, File.GetLastWriteTimeUtc(sourcePath));
                }

                metadata.FormatVersion = 3;
                File.WriteAllText(
                    Path.Combine(destinationRoot, MetaFileName),
                    JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }));
                return destinationRoot;
            }
            catch (Exception ex)
            {
                throw new IOException(
                    $"Migrazione non completata. Il vault originale è intatto; la copia cifrata incompleta è in '{destinationRoot}'.",
                    ex);
            }
        }

        public static string GetEncryptedEntryPath(
            string encryptedRoot,
            string relativePath,
            ReadOnlySpan<byte> masterKey,
            bool isDirectory)
        {
            var normalizedPath = NormalizeRelativePath(relativePath);
            byte[] pathBytes = Encoding.UTF8.GetBytes(normalizedPath);
            byte[] encryptedPath = Array.Empty<byte>();
            try
            {
                encryptedPath = EncryptBytes(pathBytes, masterKey);
                var extension = isDirectory ? ".lcd" : ".lc";
                return Path.Combine(encryptedRoot, ToBase64Url(encryptedPath) + extension);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pathBytes);
                CryptographicOperations.ZeroMemory(encryptedPath);
            }
        }

        public static string DecodeEntryPath(string encryptedEntryPath, ReadOnlySpan<byte> masterKey)
        {
            byte[] encryptedPath = FromBase64Url(Path.GetFileNameWithoutExtension(encryptedEntryPath));
            byte[] plainPath = Array.Empty<byte>();
            try
            {
                plainPath = DecryptBytes(encryptedPath, masterKey);
                var relativePath = Encoding.UTF8.GetString(plainPath);
                return NormalizeRelativePath(relativePath);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encryptedPath);
                CryptographicOperations.ZeroMemory(plainPath);
            }
        }

        internal static string NormalizeRelativePath(string relativePath)
        {
            var normalized = relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(normalized)
                || Path.IsPathRooted(normalized)
                || normalized.Split(Path.DirectorySeparatorChar).Any(part =>
                    string.IsNullOrWhiteSpace(part) || part == "." || part == ".."))
            {
                throw new CryptographicException("Percorso cifrato non valido.");
            }

            return normalized;
        }

        private static bool IsSameOrDescendantPath(string root, string candidate)
        {
            var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var normalizedCandidate = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return normalizedCandidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
        }

        public static void EncryptRelativeDirectory(
            string plainRoot,
            string sourcePlainDir,
            string encryptedRoot,
            ReadOnlySpan<byte> masterKey)
        {
            string relPath = Path.GetRelativePath(plainRoot, sourcePlainDir);
            if (relPath == ".") return;
            byte[] pathBytes = Encoding.UTF8.GetBytes(relPath);
            byte[] encryptedPath = Array.Empty<byte>();
            try
            {
                encryptedPath = EncryptBytes(pathBytes, masterKey);
                string encName = ToBase64Url(encryptedPath) + ".lcd";
                File.WriteAllBytes(Path.Combine(encryptedRoot, encName), Array.Empty<byte>());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pathBytes);
                CryptographicOperations.ZeroMemory(encryptedPath);
            }
        }

        public static void EncryptRelativeFile(
            string plainRoot,
            string sourcePlainFile,
            string encryptedRoot,
            ReadOnlySpan<byte> masterKey)
        {
            string relPath = Path.GetRelativePath(plainRoot, sourcePlainFile);
            byte[] pathBytes = Encoding.UTF8.GetBytes(relPath);
            byte[] plainData = Array.Empty<byte>();
            byte[] encryptedPath = Array.Empty<byte>();
            byte[] encryptedData = Array.Empty<byte>();
            try
            {
                encryptedPath = EncryptBytes(pathBytes, masterKey);
                plainData = File.ReadAllBytes(sourcePlainFile);
                encryptedData = EncryptBytes(plainData, masterKey);
                string encName = ToBase64Url(encryptedPath) + ".lc";
                File.WriteAllBytes(Path.Combine(encryptedRoot, encName), encryptedData);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pathBytes);
                CryptographicOperations.ZeroMemory(plainData);
                CryptographicOperations.ZeroMemory(encryptedPath);
                CryptographicOperations.ZeroMemory(encryptedData);
            }
        }

        private static void EncryptRelativeFileChunked(
            string plainRoot,
            string sourcePlainFile,
            string encryptedRoot,
            ReadOnlySpan<byte> masterKey,
            bool bindToPath)
        {
            string relPath = Path.GetRelativePath(plainRoot, sourcePlainFile);
            var destinationPath = GetEncryptedEntryPath(encryptedRoot, relPath, masterKey, isDirectory: false);
            ChunkedAesGcmFile.EncryptPlainFile(
                sourcePlainFile,
                destinationPath,
                masterKey,
                bindToPath ? relPath : null);
        }

        public static void EncryptExistingFolderInPlace(
            string folderRoot,
            ReadOnlySpan<byte> masterKey,
            int formatVersion = 1)
        {
            string stagingRoot = Path.Combine(
                Path.GetTempPath(),
                "CiaoDev_LocalCrypt",
                "encrypt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingRoot);

            var sourceDirs = Directory.GetDirectories(folderRoot, "*", SearchOption.AllDirectories).ToArray();
            var sourceFiles = Directory.GetFiles(folderRoot, "*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    string name = Path.GetFileName(f);
                    return !name.Equals(MetaFileName, StringComparison.OrdinalIgnoreCase)
                        && !name.Equals(MetaFileName + ".tmp", StringComparison.OrdinalIgnoreCase);
                })
                .ToArray();

            var movedDestinations = new List<string>();
            var originalDeleted = false;
            try
            {
                foreach (var dir in sourceDirs)
                    EncryptRelativeDirectory(folderRoot, dir, stagingRoot, masterKey);

                foreach (var file in sourceFiles)
                {
                    if (formatVersion >= 2)
                        EncryptRelativeFileChunked(folderRoot, file, stagingRoot, masterKey, formatVersion >= 3);
                    else
                        EncryptRelativeFile(folderRoot, file, stagingRoot, masterKey);
                }

                foreach (var staged in Directory.GetFiles(stagingRoot))
                {
                    string destination = Path.Combine(folderRoot, Path.GetFileName(staged));
                    File.Move(staged, destination, overwrite: true);
                    movedDestinations.Add(destination);
                }

                foreach (var file in sourceFiles)
                {
                    File.Delete(file);
                    originalDeleted = true;
                }

                originalDeleted = true;
                foreach (var dir in Directory.GetDirectories(folderRoot))
                {
                    if (!dir.EndsWith(".lc", StringComparison.OrdinalIgnoreCase))
                        Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Se nessun originale è stato cancellato, rimuovi i blocchi già spostati:
                // la cartella torna com'era e si può riprovare.
                if (!originalDeleted)
                {
                    foreach (var destination in movedDestinations)
                    {
                        try { File.Delete(destination); }
                        catch { }
                    }
                }
                throw;
            }
            finally
            {
                if (Directory.Exists(stagingRoot))
                {
                    try { Directory.Delete(stagingRoot, recursive: true); }
                    catch { }
                }
            }
        }
    }
}
