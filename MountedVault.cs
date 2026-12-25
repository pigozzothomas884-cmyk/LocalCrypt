using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using DokanNet;

namespace LocalCrypt;

public sealed class MountedVault : IDisposable
{
    private static readonly TimeSpan AutoLockTimeout = TimeSpan.FromSeconds(60);

    private readonly DokanHost _host;
    private readonly SecureKeyBuffer _masterKey;
    private readonly DokanVaultFileSystem _fileSystem;
    private readonly System.Threading.Timer _autoLockTimer;
    private readonly object _stateLock = new();
    private long _lastActivityTick = Environment.TickCount64;
    private DokanInstance? _dokanInstance;
    private int _activeOperations;
    private int _activeActivityOperations;
    private int _lockWorkerRunning;
    private bool _pendingLock;
    private bool _disposed;

    public string DriveLetter { get; }
    public string DiskName { get; }
    public string EncryptedFolder { get; }
    public bool SyncSucceeded { get; private set; } = true;
    public Exception? LastSyncError { get; private set; }
    public int ActiveOperations => Volatile.Read(ref _activeOperations);

    public bool IsPendingLock
    {
        get
        {
            lock (_stateLock)
                return _pendingLock;
        }
    }

    public TimeSpan AutoLockRemaining
    {
        get
        {
            var elapsed = TimeSpan.FromMilliseconds(
                Environment.TickCount64 - Interlocked.Read(ref _lastActivityTick));
            var remaining = AutoLockTimeout - elapsed;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public event Action<MountedVault>? StateChanged;
    public event Action<MountedVault>? Locked;

    public MountedVault(
        DokanHost host,
        string driveLetter,
        string diskName,
        string encryptedFolder,
        byte[] masterKey)
    {
        _host = host;
        DriveLetter = driveLetter.TrimEnd('\\', ':').ToUpperInvariant() + ":";
        if (DriveLetter.Length != 2 || DriveLetter[0] < 'A' || DriveLetter[0] > 'Z')
            throw new ArgumentException("Lettera unità non valida.", nameof(driveLetter));

        DiskName = string.IsNullOrWhiteSpace(diskName) ? "Disco Cifrato" : diskName.Trim();
        EncryptedFolder = Path.GetFullPath(encryptedFolder);
        _masterKey = new SecureKeyBuffer(masterKey);

        try
        {
            _fileSystem = new DokanVaultFileSystem(this, EncryptedFolder, _masterKey);
            _dokanInstance = _host.Mount(DriveLetter, _fileSystem);
            _autoLockTimer = new System.Threading.Timer(
                _ => CheckAutoLock(),
                null,
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(1));
        }
        catch
        {
            if (_dokanInstance is not null)
            {
                try
                {
                    _host.Unmount(DriveLetter);
                    _dokanInstance.Dispose();
                }
                catch (Exception unmountError)
                {
                    Trace.TraceError($"Dokan unmount after failed mount failed for {DriveLetter}: {unmountError}");
                }
                _dokanInstance = null;
            }
            _fileSystem?.Dispose();
            _masterKey.Dispose();
            throw;
        }
    }

    internal OperationLease? TryBeginOperation(bool activity = true)
    {
        OperationLease lease;
        lock (_stateLock)
        {
            if (_disposed || _pendingLock)
                return null;

            Interlocked.Increment(ref _activeOperations);
            lease = new OperationLease(this, activity);
            if (activity)
            {
                Interlocked.Increment(ref _activeActivityOperations);
                Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount64);
            }
        }

        RaiseStateChanged();
        return lease;
    }

    public void RequestLock()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _pendingLock = true;
            _autoLockTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        RaiseStateChanged();
        TryStartLockWorker();
    }

    public void ForceLock()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _pendingLock = true;
            _autoLockTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        RaiseStateChanged();
        TryStartLockWorker();
    }

    public void ForceUnmountAndClear()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _pendingLock = false;
        }

        _autoLockTimer.Dispose();
        try
        {
            _host.Unmount(DriveLetter);
            _dokanInstance?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Dokan unmount failed for {DriveLetter}: {ex}");
        }
        finally
        {
            _dokanInstance = null;
            _fileSystem.Dispose();
            _masterKey.Dispose();
        }

        RaiseStateChanged();
        try { Locked?.Invoke(this); }
        catch (Exception ex) { Trace.TraceError($"Locked event handler failed: {ex}"); }
    }

    public void Dispose() => RequestLock();

    private void CheckAutoLock()
    {
        var shouldLock = false;
        lock (_stateLock)
        {
            if (_disposed || _pendingLock)
                return;

            if (ActiveOperations > 0)
            {
                if (Volatile.Read(ref _activeActivityOperations) > 0)
                    Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount64);
            }
            else if (AutoLockRemaining <= TimeSpan.Zero)
            {
                _pendingLock = true;
                _autoLockTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                shouldLock = true;
            }
        }

        if (shouldLock)
        {
            RaiseStateChanged();
            TryStartLockWorker();
        }
        else
        {
            RaiseStateChanged();
        }
    }

    private void TryStartLockWorker()
    {
        lock (_stateLock)
        {
            if (_disposed || !_pendingLock || ActiveOperations != 0 || _lockWorkerRunning != 0)
                return;
            _lockWorkerRunning = 1;
        }

        _ = Task.Run(() => LockWorker(flushPendingWrites: true));
    }

    private void LockWorker(bool flushPendingWrites)
    {
        try
        {
            if (ActiveOperations != 0)
                return;

            if (flushPendingWrites)
                _fileSystem.FlushAll();

            if (ActiveOperations != 0)
                return;

            ForceUnmountAndClear();
        }
        catch (Exception ex)
        {
            LastSyncError = ex;
            SyncSucceeded = false;
            lock (_stateLock)
                _pendingLock = false;
            Trace.TraceError($"Vault lock failed for {DriveLetter}: {ex}");
            RaiseStateChanged();
        }
        finally
        {
            lock (_stateLock)
                _lockWorkerRunning = 0;
            if (!_disposed && _pendingLock && ActiveOperations == 0)
                TryStartLockWorker();
        }
    }

    private void CompleteOperation(bool wasActivity)
    {
        if (wasActivity)
            Interlocked.Decrement(ref _activeActivityOperations);
        var remaining = Interlocked.Decrement(ref _activeOperations);
        if (remaining < 0)
            throw new InvalidOperationException("Contatore ActiveOperations incoerente.");

        RaiseStateChanged();
        if (remaining == 0)
            TryStartLockWorker();
    }

    internal void RecordStorageError(Exception exception)
    {
        LastSyncError = exception;
        SyncSucceeded = false;
        RaiseStateChanged();
    }

    internal void RecordStorageSuccess()
    {
        LastSyncError = null;
        SyncSucceeded = true;
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(this); }
        catch (Exception ex) { Trace.TraceError($"Vault state handler failed: {ex}"); }
    }

    internal sealed class OperationLease : IDisposable
    {
        private MountedVault? _owner;
        private bool _activity;

        public OperationLease(MountedVault owner, bool activity)
        {
            _owner = owner;
            _activity = activity;
        }

        public void MarkActivity()
        {
            var owner = Volatile.Read(ref _owner);
            if (owner is null)
                return;

            lock (owner._stateLock)
            {
                if (_owner is null || _activity)
                    return;
                _activity = true;
                Interlocked.Increment(ref owner._activeActivityOperations);
                Interlocked.Exchange(ref owner._lastActivityTick, Environment.TickCount64);
            }
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null)
                return;

            bool wasActivity;
            lock (owner._stateLock)
                wasActivity = _activity;
            owner.CompleteOperation(wasActivity);
        }
    }
}
