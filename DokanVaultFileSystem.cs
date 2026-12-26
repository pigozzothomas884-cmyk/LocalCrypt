using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using DokanNet;

namespace LocalCrypt;

internal sealed class DokanVaultFileSystem : IDokanOperations, IDisposable
{
    private readonly MountedVault _vault;
    private readonly string _root;
    private readonly SecureKeyBuffer _key;
    private readonly int _formatVersion;
    private const string LockTriggerFileName = "!Blocca Disco.lnk";
    private readonly object _entriesLock = new();
    private readonly Dictionary<string, VaultEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<VaultFileContext> _openContexts = new();
    private readonly byte[]? _lockTriggerBytes;
    private readonly DateTime _lockTriggerTimestampUtc;
    private bool _disposed;

    public DokanVaultFileSystem(MountedVault vault, string root, SecureKeyBuffer key)
    {
        _vault = vault;
        _root = Path.GetFullPath(root);
        _key = key;
        _formatVersion = VaultCrypto.ReadMetadata(_root).FormatVersion;
        if (_formatVersion is < 1 or > 3)
            throw new InvalidDataException($"Versione del vault non supportata: {_formatVersion}.");
        _lockTriggerBytes = TryCreateLockTriggerShortcut();
        _lockTriggerTimestampUtc = DateTime.UtcNow;
        LoadEntries();
    }

    public NtStatus CreateFile(
        string fileName,
        DokanNet.FileAccess access,
        FileShare share,
        FileMode mode,
        FileOptions options,
        FileAttributes attributes,
        IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation(activity: false);
        if (operation is null)
            return DokanResult.AccessDenied;

        try
        {
            var relativePath = NormalizeVirtualPath(fileName);
            if (relativePath.Length == 0)
            {
                info.IsDirectory = true;
                info.Context = new VaultFileContext(null, true, Array.Empty<byte>(), _formatVersion >= 2, 0);
                return DokanResult.Success;
            }

            if (IsLockTriggerPath(relativePath))
            {
                if (info.IsDirectory)
                    return DokanResult.NotADirectory;
                if (mode == FileMode.CreateNew)
                    return DokanResult.FileExists;
                if (mode is FileMode.Create or FileMode.Truncate)
                    return DokanResult.AccessDenied;
                info.IsDirectory = false;
                info.Context = new VaultFileContext(null, false, Array.Empty<byte>(), false, _lockTriggerBytes?.Length ?? 0, isLockTrigger: true);
                operation.MarkActivity();
                return mode == FileMode.OpenOrCreate ? DokanResult.AlreadyExists : DokanResult.Success;
            }

            lock (_entriesLock)
            {
                var exists = _entries.TryGetValue(relativePath, out var entry);
                var isDirectory = exists ? entry!.IsDirectory : info.IsDirectory;

                if (exists && mode == FileMode.CreateNew)
                    return DokanResult.FileExists;
                if (exists && info.IsDirectory && !isDirectory)
                    return DokanResult.NotADirectory;
                if (!exists && mode == FileMode.Open)
                    return DokanResult.FileNotFound;
                if (!exists && mode == FileMode.Truncate)
                    return DokanResult.FileNotFound;
                if (!exists && !HasParentDirectory(relativePath))
                    return DokanResult.PathNotFound;

                if (isDirectory)
                {
                    if (!exists)
                    {
                        if (mode == FileMode.Open || mode == FileMode.Truncate)
                            return DokanResult.PathNotFound;

                        var physicalPath = _key.Use(key =>
                            VaultCrypto.GetEncryptedEntryPath(_root, relativePath, key, isDirectory: true));
                        File.WriteAllBytes(physicalPath, Array.Empty<byte>());
                        entry = new VaultEntry(relativePath, physicalPath, true);
                        _entries.Add(relativePath, entry);
                    }

                    info.IsDirectory = true;
                    info.Context = new VaultFileContext(entry, true, Array.Empty<byte>(), _formatVersion >= 2, 0);
                    return exists && mode is FileMode.Create or FileMode.OpenOrCreate
                        ? DokanResult.AlreadyExists
                        : DokanResult.Success;
                }

                var physicalFile = exists
                    ? entry!.PhysicalPath
                    : _key.Use(key => VaultCrypto.GetEncryptedEntryPath(_root, relativePath, key, isDirectory: false));
                if (!exists)
                {
                    entry = new VaultEntry(relativePath, physicalFile, false);
                    if (_formatVersion >= 2)
                        _key.Use(key =>
                        {
                            ChunkedAesGcmFile.CreateEmpty(
                                physicalFile,
                                key,
                                _formatVersion >= 3 ? relativePath : null);
                            return true;
                        });
                    else
                    {
                        var encryptedEmpty = _key.Use(key => VaultCrypto.EncryptBytes(ReadOnlySpan<byte>.Empty, key));
                        try { File.WriteAllBytes(physicalFile, encryptedEmpty); }
                        finally { CryptographicOperations.ZeroMemory(encryptedEmpty); }
                    }
                    _entries.Add(relativePath, entry);
                }

                byte[] data = Array.Empty<byte>();
                long length = 0;
                var truncate = exists && mode is FileMode.Create or FileMode.Truncate;
                lock (entry!.Sync)
                {
                    if (_formatVersion >= 2)
                    {
                        if (truncate)
                            _key.Use(key => ChunkedAesGcmFile.SetLength(
                                physicalFile,
                                key,
                                0,
                                _formatVersion >= 3 ? relativePath : null));
                        else if (exists)
                            length = _key.Use(key => ChunkedAesGcmFile.GetLength(
                                physicalFile,
                                key,
                                _formatVersion >= 3 ? relativePath : null));
                    }
                    else if (exists && !truncate)
                    {
                        data = _key.Use(key => VaultCrypto.DecryptBytes(File.ReadAllBytes(physicalFile), key));
                        length = data.LongLength;
                    }
                }

                var context = new VaultFileContext(entry, false, data, _formatVersion >= 2, length)
                {
                    Dirty = _formatVersion < 2 && (!exists || truncate)
                };
                info.Context = context;
                info.IsDirectory = false;
                _openContexts.Add(context);
                operation.MarkActivity();

                return exists && mode is FileMode.Create or FileMode.OpenOrCreate
                    ? DokanResult.AlreadyExists
                    : DokanResult.Success;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan CreateFile failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public void Cleanup(string fileName, IDokanFileInfo info)
    {
        if (info.DeletePending)
        {
            try
            {
                var relativePath = NormalizeVirtualPath(fileName);
                if (IsLockTriggerPath(relativePath))
                    return;
                lock (_entriesLock)
                {
                    if (_entries.TryGetValue(relativePath, out var entry))
                    {
                        lock (entry.Sync)
                        {
                            File.Delete(entry.PhysicalPath);
                            entry.Deleted = true;
                        }
                        _entries.Remove(relativePath);
                    }
                }
            }
            catch (Exception ex)
            {
                _vault.RecordStorageError(ex);
                Trace.TraceError($"Dokan Cleanup failed for '{fileName}': {ex}");
            }
        }
    }

    public void CloseFile(string fileName, IDokanFileInfo info)
    {
        if (info.Context is not VaultFileContext context)
            return;

        var persisted = true;
        try
        {
            if (_formatVersion < 2 && !context.IsDirectory && context.Dirty && context.Entry?.Deleted != true)
                Persist(context);
        }
        catch (Exception ex)
        {
            persisted = false;
            context.Closed = true;
            _vault.RecordStorageError(ex);
            Trace.TraceError($"Dokan CloseFile failed for '{fileName}': {ex}");
        }
        finally
        {
            info.Context = null;
            if (persisted)
            {
                lock (_entriesLock)
                    _openContexts.Remove(context);
                context.Dispose();
            }
        }
    }

    public NtStatus ReadFile(string fileName, byte[] buffer, out int bytesRead, long offset, IDokanFileInfo info)
    {
        bytesRead = 0;
        using var operation = _vault.TryBeginOperation();
        if (operation is null)
            return DokanResult.AccessDenied;

        if (info.Context is not VaultFileContext context || context.IsDirectory || offset < 0)
            return DokanResult.InvalidParameter;

        try
        {
            lock (context.Sync)
            {
                if (context.IsLockTrigger)
                {
                    var data = _lockTriggerBytes ?? Array.Empty<byte>();
                    if (offset < data.LongLength)
                    {
                        bytesRead = (int)Math.Min(buffer.Length, data.LongLength - offset);
                        data.AsSpan(checked((int)offset), bytesRead).CopyTo(buffer);
                    }
                    return DokanResult.Success;
                }

                if (_formatVersion >= 2)
                {
                    bytesRead = _key.Use(key => ChunkedAesGcmFile.ReadAt(
                        context.PhysicalPath!,
                        key,
                        offset,
                        buffer,
                        _formatVersion >= 3 ? context.RelativePath : null));
                    return DokanResult.Success;
                }

                if (offset >= context.Data.LongLength)
                    return DokanResult.Success;

                bytesRead = (int)Math.Min(buffer.Length, context.Data.LongLength - offset);
                context.Data.AsSpan(checked((int)offset), bytesRead).CopyTo(buffer);
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan ReadFile failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus WriteFile(string fileName, byte[] buffer, out int bytesWritten, long offset, IDokanFileInfo info)
    {
        bytesWritten = 0;
        using var operation = _vault.TryBeginOperation();
        if (operation is null)
            return DokanResult.AccessDenied;

        if (info.Context is not VaultFileContext context || context.IsDirectory || offset < 0)
            return DokanResult.InvalidParameter;
        if (context.IsLockTrigger)
            return DokanResult.AccessDenied;

        try
        {
            lock (context.Sync)
            {
                if (_formatVersion >= 2)
                {
                    context.Length = _key.Use(key => ChunkedAesGcmFile.WriteAt(
                        context.PhysicalPath!,
                        key,
                        offset,
                        buffer,
                        _formatVersion >= 3 ? context.RelativePath : null));
                    bytesWritten = buffer.Length;
                    return DokanResult.Success;
                }

                var requiredLength = checked(offset + buffer.Length);
                if (requiredLength > int.MaxValue)
                    return DokanResult.DiskFull;
                if (requiredLength > context.Data.Length)
                    ResizeData(context, (int)requiredLength);
                buffer.AsSpan().CopyTo(context.Data.AsSpan(checked((int)offset), buffer.Length));
                context.Length = context.Data.LongLength;
                context.Dirty = true;
                bytesWritten = buffer.Length;
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            _vault.RecordStorageError(ex);
            Trace.TraceError($"Dokan WriteFile failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus FlushFileBuffers(string fileName, IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation(activity: false);
        if (operation is null)
            return DokanResult.AccessDenied;

        try
        {
            if (info.Context is VaultFileContext context && !context.IsDirectory && _formatVersion < 2)
                Persist(context);
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            _vault.RecordStorageError(ex);
            Trace.TraceError($"Dokan FlushFileBuffers failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus GetFileInformation(string fileName, out FileInformation fileInfo, IDokanFileInfo info)
    {
        fileInfo = new FileInformation();
        using var operation = _vault.TryBeginOperation(activity: false);
        if (operation is null)
            return DokanResult.AccessDenied;
        try
        {
            var relativePath = NormalizeVirtualPath(fileName);
            if (relativePath.Length == 0)
            {
                fileInfo = CreateFileInformation(Path.GetFileName(_root), _root, true, 0);
                return DokanResult.Success;
            }

            if (IsLockTriggerPath(relativePath))
            {
                if (_lockTriggerBytes is null)
                    return DokanResult.FileNotFound;
                fileInfo = CreateLockTriggerInformation();
                return DokanResult.Success;
            }

            lock (_entriesLock)
            {
                if (!_entries.TryGetValue(relativePath, out var entry))
                    return DokanResult.FileNotFound;
                var size = 0L;
                if (!entry.IsDirectory)
                {
                    lock (entry.Sync)
                        size = info.Context is VaultFileContext context
                            ? context.Length
                            : GetEntryLength(entry);
                }
                fileInfo = CreateFileInformation(Path.GetFileName(relativePath), entry.PhysicalPath, entry.IsDirectory, Math.Max(0, size));
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan GetFileInformation failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus FindFiles(string fileName, out IList<FileInformation> files, IDokanFileInfo info) =>
        FindFilesWithPattern(fileName, "*", out files, info);

    public NtStatus FindFilesWithPattern(
        string fileName,
        string searchPattern,
        out IList<FileInformation> files,
        IDokanFileInfo info)
    {
        files = new List<FileInformation>();
        using var operation = _vault.TryBeginOperation(activity: false);
        if (operation is null)
            return DokanResult.AccessDenied;
        try
        {
            var parentPath = NormalizeVirtualPath(fileName);
            var pattern = string.IsNullOrEmpty(searchPattern) ? "*" : searchPattern;

            lock (_entriesLock)
            {
                foreach (var entry in _entries.Values)
                {
                    var parent = Path.GetDirectoryName(entry.RelativePath) ?? "";
                    if (!string.Equals(parent, parentPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var name = Path.GetFileName(entry.RelativePath);
                    if (!MatchesPattern(name, pattern))
                        continue;

                    var size = 0L;
                    if (!entry.IsDirectory)
                    {
                        lock (entry.Sync)
                            size = Math.Max(0, GetEntryLength(entry));
                    }
                    files.Add(CreateFileInformation(name, entry.PhysicalPath, entry.IsDirectory, size));
                }

                if (parentPath.Length == 0
                    && _lockTriggerBytes is not null
                    && !_entries.ContainsKey(LockTriggerFileName)
                    && MatchesPattern(LockTriggerFileName, pattern))
                {
                    files.Add(CreateLockTriggerInformation());
                }
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan FindFiles failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus SetFileAttributes(string fileName, FileAttributes attributes, IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation(activity: false);
        if (operation is null)
            return DokanResult.AccessDenied;
        try
        {
            if (IsLockTriggerPath(NormalizeVirtualPath(fileName)))
                return DokanResult.Success;
            if (TryGetEntry(NormalizeVirtualPath(fileName), out var entry))
            {
                lock (entry.Sync)
                    File.SetAttributes(entry.PhysicalPath, attributes);
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan SetFileAttributes failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus SetFileTime(
        string fileName,
        DateTime? creationTime,
        DateTime? lastAccessTime,
        DateTime? lastWriteTime,
        IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation(activity: false);
        if (operation is null)
            return DokanResult.AccessDenied;
        try
        {
            if (IsLockTriggerPath(NormalizeVirtualPath(fileName)))
                return DokanResult.Success;
            if (TryGetEntry(NormalizeVirtualPath(fileName), out var entry))
            {
                lock (entry.Sync)
                {
                    if (creationTime.HasValue)
                        File.SetCreationTimeUtc(entry.PhysicalPath, creationTime.Value.ToUniversalTime());
                    if (lastAccessTime.HasValue)
                        File.SetLastAccessTimeUtc(entry.PhysicalPath, lastAccessTime.Value.ToUniversalTime());
                    if (lastWriteTime.HasValue)
                        File.SetLastWriteTimeUtc(entry.PhysicalPath, lastWriteTime.Value.ToUniversalTime());
                }
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan SetFileTime failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus DeleteFile(string fileName, IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation();
        if (operation is null)
            return DokanResult.AccessDenied;
        try
        {
            var relativePath = NormalizeVirtualPath(fileName);
            if (IsLockTriggerPath(relativePath))
                return DokanResult.AccessDenied;
            if (!TryGetEntry(relativePath, out var entry))
                return DokanResult.FileNotFound;
            return entry.IsDirectory ? DokanResult.AccessDenied : DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan DeleteFile failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus DeleteDirectory(string fileName, IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation();
        if (operation is null)
            return DokanResult.AccessDenied;
        try
        {
            var relativePath = NormalizeVirtualPath(fileName);
            if (!TryGetEntry(relativePath, out var entry) || !entry.IsDirectory)
                return DokanResult.PathNotFound;

            lock (_entriesLock)
            {
                if (_entries.Values.Any(candidate =>
                        candidate.RelativePath.StartsWith(relativePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    return DokanResult.DirectoryNotEmpty;
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan DeleteDirectory failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus MoveFile(string oldName, string newName, bool replace, IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation();
        if (operation is null)
            return DokanResult.AccessDenied;

        var oldPath = NormalizeVirtualPath(oldName);
        var newPath = NormalizeVirtualPath(newName);
        try
        {
            if (IsLockTriggerPath(oldPath) || IsLockTriggerPath(newPath))
                return DokanResult.AccessDenied;
            lock (_entriesLock)
            {
                if (!_entries.TryGetValue(oldPath, out var source))
                    return DokanResult.FileNotFound;
                if (!HasParentDirectory(newPath))
                    return DokanResult.PathNotFound;
                if (source.IsDirectory
                    && newPath.StartsWith(oldPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return DokanResult.InvalidParameter;

                var affected = _entries.Values
                    .Where(entry => entry.RelativePath.Equals(oldPath, StringComparison.OrdinalIgnoreCase)
                        || (source.IsDirectory && entry.RelativePath.StartsWith(oldPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var replacements = _entries.Values
                    .Where(entry => !affected.Contains(entry)
                        && (entry.RelativePath.Equals(newPath, StringComparison.OrdinalIgnoreCase)
                            || (source.IsDirectory && entry.RelativePath.StartsWith(newPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
                    .ToArray();

                if (replacements.Length > 0 && !replace)
                    return DokanResult.FileExists;
                if (replacements.Any(entry => entry.IsDirectory != source.IsDirectory)
                    && replacements.Any(entry => entry.RelativePath.Equals(newPath, StringComparison.OrdinalIgnoreCase)))
                    return source.IsDirectory ? DokanResult.NotADirectory : DokanResult.InvalidParameter;
                if (source.IsDirectory && replacements.Any(entry =>
                        !entry.RelativePath.Equals(newPath, StringComparison.OrdinalIgnoreCase)))
                    return DokanResult.DirectoryNotEmpty;

                var moves = affected.Select(entry =>
                {
                    var suffix = entry.RelativePath.Length == oldPath.Length
                        ? ""
                        : entry.RelativePath.Substring(oldPath.Length);
                    var targetRelative = newPath + suffix;
                    var targetPhysical = _key.Use(key =>
                        VaultCrypto.GetEncryptedEntryPath(_root, targetRelative, key, entry.IsDirectory));
                    return new EntryMove(
                        entry,
                        entry.RelativePath,
                        targetRelative,
                        targetPhysical,
                        Path.Combine(_root, ".lc-move-" + Guid.NewGuid().ToString("N")));
                }).ToArray();
                var backups = replacements.Select(entry =>
                    (Entry: entry, Path: Path.Combine(_root, ".lc-replace-" + Guid.NewGuid().ToString("N"))))
                    .ToArray();
                var lockedEntries = affected.Concat(replacements)
                    .Distinct()
                    .OrderBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var enteredLocks = new List<object>(lockedEntries.Length);

                try
                {
                    foreach (var entry in lockedEntries)
                    {
                        Monitor.Enter(entry.Sync);
                        enteredLocks.Add(entry.Sync);
                    }

                    foreach (var move in moves)
                    {
                        if (_entries.TryGetValue(move.NewRelativePath, out var collision)
                            && !affected.Contains(collision)
                            && !replacements.Contains(collision))
                            return DokanResult.FileExists;
                        if (File.Exists(move.NewPhysicalPath))
                            return DokanResult.FileExists;
                    }

                    foreach (var move in moves)
                        File.Move(move.Entry.PhysicalPath, move.TemporaryPath);
                    foreach (var backup in backups)
                        File.Move(backup.Entry.PhysicalPath, backup.Path);
                    foreach (var move in moves)
                    {
                        if (_formatVersion >= 3 && !move.Entry.IsDirectory)
                        {
                            var reboundPath = move.TemporaryPath + ".rebound";
                            _key.Use(key =>
                            {
                                ChunkedAesGcmFile.RebindPath(
                                    move.TemporaryPath,
                                    reboundPath,
                                    key,
                                    move.OldRelativePath,
                                    move.NewRelativePath);
                                return true;
                            });
                            File.Move(reboundPath, move.NewPhysicalPath);
                        }
                        else
                        {
                            File.Move(move.TemporaryPath, move.NewPhysicalPath);
                        }
                    }

                    foreach (var move in moves)
                    {
                        if (File.Exists(move.TemporaryPath))
                            File.Delete(move.TemporaryPath);
                    }

                    foreach (var move in moves)
                        _entries.Remove(move.Entry.RelativePath);
                    foreach (var backup in backups)
                    {
                        _entries.Remove(backup.Entry.RelativePath);
                        backup.Entry.Deleted = true;
                    }
                    foreach (var move in moves)
                    {
                        move.Entry.RelativePath = move.NewRelativePath;
                        move.Entry.PhysicalPath = move.NewPhysicalPath;
                        _entries.Add(move.NewRelativePath, move.Entry);
                    }

                    foreach (var backup in backups)
                    {
                        try { File.Delete(backup.Path); }
                        catch (Exception cleanupError)
                        {
                            Trace.TraceError($"Could not remove replaced encrypted entry: {cleanupError}");
                        }
                    }
                    return DokanResult.Success;
                }
                catch
                {
                    foreach (var move in moves.Reverse())
                    {
                        var reboundPath = move.TemporaryPath + ".rebound";
                        if (File.Exists(move.TemporaryPath) && !File.Exists(move.Entry.PhysicalPath))
                        {
                            File.Move(move.TemporaryPath, move.Entry.PhysicalPath);
                            if (File.Exists(move.NewPhysicalPath))
                                File.Delete(move.NewPhysicalPath);
                        }
                        else if (File.Exists(move.NewPhysicalPath) && !File.Exists(move.Entry.PhysicalPath))
                        {
                            if (_formatVersion >= 3 && !move.Entry.IsDirectory)
                            {
                                _key.Use(key =>
                                {
                                    ChunkedAesGcmFile.RebindPath(
                                        move.NewPhysicalPath,
                                        reboundPath,
                                        key,
                                        move.NewRelativePath,
                                        move.OldRelativePath);
                                    return true;
                                });
                                File.Move(reboundPath, move.Entry.PhysicalPath);
                                File.Delete(move.NewPhysicalPath);
                            }
                            else
                            {
                                File.Move(move.NewPhysicalPath, move.Entry.PhysicalPath);
                            }
                        }
                        if (File.Exists(reboundPath))
                            File.Delete(reboundPath);
                    }
                    foreach (var backup in backups.Reverse())
                        if (File.Exists(backup.Path) && !File.Exists(backup.Entry.PhysicalPath))
                            File.Move(backup.Path, backup.Entry.PhysicalPath);
                    throw;
                }
                finally
                {
                    for (var index = enteredLocks.Count - 1; index >= 0; index--)
                        Monitor.Exit(enteredLocks[index]);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan MoveFile failed from '{oldName}' to '{newName}': {ex}");
            return MapException(ex);
        }
    }

    public NtStatus SetEndOfFile(string fileName, long length, IDokanFileInfo info) =>
        SetFileLength(fileName, length, info);

    public NtStatus SetAllocationSize(string fileName, long length, IDokanFileInfo info) =>
        SetFileLength(fileName, length, info);

    public NtStatus LockFile(string fileName, long offset, long length, IDokanFileInfo info) =>
        DokanResult.Success;

    public NtStatus UnlockFile(string fileName, long offset, long length, IDokanFileInfo info) =>
        DokanResult.Success;

    public NtStatus GetDiskFreeSpace(
        out long freeBytesAvailable,
        out long totalNumberOfBytes,
        out long totalNumberOfFreeBytes,
        IDokanFileInfo info)
    {
        try
        {
            var root = Path.GetPathRoot(_root);
            if (string.IsNullOrEmpty(root))
                throw new IOException("Percorso del vault non valido.");
            var drive = new DriveInfo(root);
            freeBytesAvailable = drive.AvailableFreeSpace;
            totalNumberOfBytes = drive.TotalSize;
            totalNumberOfFreeBytes = drive.TotalFreeSpace;
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan GetDiskFreeSpace failed: {ex}");
            freeBytesAvailable = 0;
            totalNumberOfBytes = 0;
            totalNumberOfFreeBytes = 0;
            return MapException(ex);
        }
    }

    public NtStatus GetVolumeInformation(
        out string volumeLabel,
        out FileSystemFeatures features,
        out string fileSystemName,
        out uint maximumComponentLength,
        IDokanFileInfo info)
    {
        volumeLabel = _vault.DiskName;
        features = FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk;
        fileSystemName = "LocalCrypt";
        maximumComponentLength = 255;
        return DokanResult.Success;
    }

    public NtStatus GetFileSecurity(
        string fileName,
        out FileSystemSecurity security,
        AccessControlSections sections,
        IDokanFileInfo info)
    {
        security = null!;
        return NtStatus.NotImplemented;
    }

    public NtStatus SetFileSecurity(
        string fileName,
        FileSystemSecurity security,
        AccessControlSections sections,
        IDokanFileInfo info) =>
        NtStatus.NotImplemented;

    public NtStatus Mounted(string mountPoint, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus Unmounted(IDokanFileInfo info) => DokanResult.Success;

    public NtStatus FindStreams(string fileName, out IList<FileInformation> streams, IDokanFileInfo info)
    {
        streams = Array.Empty<FileInformation>();
        return DokanResult.Success;
    }

    public void FlushAll()
    {
        VaultFileContext[] contexts;
        lock (_entriesLock)
            contexts = _openContexts.ToArray();

        foreach (var context in contexts)
        {
            if (!context.IsDirectory && context.Dirty)
                Persist(context);

            if (context.Closed && !context.Dirty)
            {
                lock (_entriesLock)
                    _openContexts.Remove(context);
                context.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        VaultFileContext[] contexts;
        lock (_entriesLock)
        {
            contexts = _openContexts.ToArray();
            _openContexts.Clear();
        }

        foreach (var context in contexts)
            context.Dispose();
    }

    private NtStatus SetFileLength(string fileName, long length, IDokanFileInfo info)
    {
        using var operation = _vault.TryBeginOperation();
        if (operation is null)
            return DokanResult.AccessDenied;
        if (length < 0 || (_formatVersion < 2 && length > int.MaxValue))
            return DokanResult.DiskFull;
        if (info.Context is not VaultFileContext context || context.IsDirectory)
            return DokanResult.InvalidParameter;
        if (context.IsLockTrigger)
            return DokanResult.AccessDenied;

        try
        {
            lock (context.Sync)
            {
                if (_formatVersion >= 2)
                {
                    context.Length = _key.Use(key => ChunkedAesGcmFile.SetLength(
                        context.PhysicalPath!,
                        key,
                        length,
                        _formatVersion >= 3 ? context.RelativePath : null));
                }
                else
                {
                    ResizeData(context, (int)length);
                    context.Length = length;
                    context.Dirty = true;
                }
            }
            return DokanResult.Success;
        }
        catch (Exception ex)
        {
            _vault.RecordStorageError(ex);
            Trace.TraceError($"Dokan SetFileLength failed for '{fileName}': {ex}");
            return MapException(ex);
        }
    }

    private void Persist(VaultFileContext context)
    {
        lock (context.Sync)
        {
            if (!context.Dirty || context.IsDirectory || _disposed || _formatVersion >= 2)
                return;

            if (context.Entry?.Deleted == true)
            {
                CryptographicOperations.ZeroMemory(context.Data);
                context.Data = Array.Empty<byte>();
                context.Length = 0;
                context.Dirty = false;
                return;
            }

            byte[] encrypted = _key.Use(key => VaultCrypto.EncryptBytes(context.Data, key));
            var temporaryPath = Path.Combine(_root, ".lc-write-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllBytes(temporaryPath, encrypted);
                File.Move(temporaryPath, context.PhysicalPath!, overwrite: true);
                context.Dirty = false;
                _vault.RecordStorageSuccess();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encrypted);
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }
    }

    private void LoadEntries()
    {
        foreach (var physicalPath in Directory.EnumerateFiles(_root, "*.lc", SearchOption.TopDirectoryOnly)
                     .Concat(Directory.EnumerateFiles(_root, "*.lcd", SearchOption.TopDirectoryOnly)))
        {
            var isDirectory = physicalPath.EndsWith(".lcd", StringComparison.OrdinalIgnoreCase);
            var relativePath = _key.Use(key => VaultCrypto.DecodeEntryPath(physicalPath, key));
            var safePath = NormalizeVirtualPath(relativePath);
            if (safePath.Length == 0 || _entries.ContainsKey(safePath))
                throw new CryptographicException("Il vault contiene percorsi duplicati o non validi.");

            _entries.Add(safePath, new VaultEntry(safePath, physicalPath, isDirectory));
        }
    }

    private long GetEntryLength(VaultEntry entry) =>
        _formatVersion >= 2
            ? _key.Use(key => ChunkedAesGcmFile.GetLength(
                entry.PhysicalPath,
                key,
                _formatVersion >= 3 ? entry.RelativePath : null))
            : Math.Max(0, new FileInfo(entry.PhysicalPath).Length - 28);

    private bool HasParentDirectory(string relativePath)
    {
        var parent = Path.GetDirectoryName(relativePath);
        return string.IsNullOrEmpty(parent) || _entries.TryGetValue(parent, out var entry) && entry.IsDirectory;
    }

    private bool TryGetEntry(string relativePath, out VaultEntry entry)
    {
        lock (_entriesLock)
            return _entries.TryGetValue(relativePath, out entry!);
    }

    private static bool IsLockTriggerPath(string relativePath) =>
        relativePath.Equals(LockTriggerFileName, StringComparison.OrdinalIgnoreCase);

    private FileInformation CreateLockTriggerInformation() => new()
    {
        FileName = LockTriggerFileName,
        Attributes = FileAttributes.ReadOnly,
        CreationTime = _lockTriggerTimestampUtc,
        LastAccessTime = _lockTriggerTimestampUtc,
        LastWriteTime = _lockTriggerTimestampUtc,
        Length = _lockTriggerBytes?.Length ?? 0
    };

    private static byte[]? TryCreateLockTriggerShortcut()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            return null;

        var temporaryPath = Path.Combine(
            Path.GetTempPath(),
            "LocalCrypt-lock-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            var shortcut = shell.CreateShortcut(temporaryPath);
            shortcut.TargetPath = exePath;
            shortcut.Arguments = "--lock";
            shortcut.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            shortcut.IconLocation = exePath + ",0";
            shortcut.Description = "Blocca LocalCrypt e smonta il volume";
            shortcut.Save();
            return File.ReadAllBytes(temporaryPath);
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
            }
        }
    }

    private static FileInformation CreateFileInformation(string name, string physicalPath, bool isDirectory, long length)
    {
        var fileInfo = new FileInfo(physicalPath);
        return new FileInformation
        {
            FileName = name,
            Attributes = isDirectory ? FileAttributes.Directory : File.GetAttributes(physicalPath),
            CreationTime = fileInfo.Exists ? fileInfo.CreationTimeUtc : DateTime.UtcNow,
            LastAccessTime = fileInfo.Exists ? fileInfo.LastAccessTimeUtc : DateTime.UtcNow,
            LastWriteTime = fileInfo.Exists ? fileInfo.LastWriteTimeUtc : DateTime.UtcNow,
            Length = length
        };
    }

    private static string NormalizeVirtualPath(string path)
    {
        var normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Trim(Path.DirectorySeparatorChar);
        if (normalized.Length == 0)
            return "";
        if (Path.IsPathRooted(normalized)
            || normalized.Split(Path.DirectorySeparatorChar).Any(part =>
                string.IsNullOrWhiteSpace(part) || part == "." || part == ".."))
            throw new InvalidDataException("Percorso file non valido.");
        return normalized;
    }

    private static bool MatchesPattern(string name, string pattern)
    {
        if (pattern == "*")
            return true;
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase);
        var escaped = System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".");
        return System.Text.RegularExpressions.Regex.IsMatch(
            name,
            "^" + escaped + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static void ResizeData(VaultFileContext context, int newLength)
    {
        var replacement = new byte[newLength];
        context.Data.AsSpan(0, Math.Min(context.Data.Length, newLength)).CopyTo(replacement);
        CryptographicOperations.ZeroMemory(context.Data);
        context.Data = replacement;
    }

    private static NtStatus MapException(Exception exception) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => DokanResult.FileNotFound,
        UnauthorizedAccessException => DokanResult.AccessDenied,
        CryptographicException => DokanResult.AccessDenied,
        InvalidDataException or ArgumentException => DokanResult.InvalidParameter,
        IOException => DokanResult.DiskFull,
        _ => NtStatus.InternalError
    };

    private sealed class VaultEntry(string relativePath, string physicalPath, bool isDirectory)
    {
        public string RelativePath { get; set; } = relativePath;
        public string PhysicalPath { get; set; } = physicalPath;
        public bool IsDirectory { get; } = isDirectory;
        public object Sync { get; } = new();
        public bool Deleted { get; set; }
    }

    private sealed record EntryMove(
        VaultEntry Entry,
        string OldRelativePath,
        string NewRelativePath,
        string NewPhysicalPath,
        string TemporaryPath);

    private sealed class VaultFileContext(
        VaultEntry? entry,
        bool isDirectory,
        byte[] data,
        bool isChunked,
        long length,
        bool isLockTrigger = false) : IDisposable
    {
        private readonly object _sync = new();
        public object Sync => Entry?.Sync ?? _sync;
        public VaultEntry? Entry { get; } = entry;
        public string RelativePath => Entry?.RelativePath ?? "";
        public bool IsDirectory { get; } = isDirectory;
        public bool IsChunked { get; } = isChunked;
        public bool IsLockTrigger { get; } = isLockTrigger;
        public byte[] Data { get; set; } = data;
        public string? PhysicalPath => Entry?.PhysicalPath;
        public long Length { get; set; } = length;
        public bool Dirty { get; set; }
        public bool Closed { get; set; }

        public void Dispose()
        {
            lock (Sync)
            {
                CryptographicOperations.ZeroMemory(Data);
                Data = Array.Empty<byte>();
                Dirty = false;
            }
        }
    }
}
