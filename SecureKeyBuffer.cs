using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace LocalCrypt;

public delegate TResult SecureKeyOperation<TResult>(ReadOnlySpan<byte> key);

public sealed unsafe class SecureKeyBuffer : IDisposable
{
    private const uint SameProcess = 0;
    private readonly object _sync = new();
    private byte* _key;
    private readonly int _length;
    private bool _isProtected;
    private bool _disposed;

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectMemory(IntPtr data, uint length, uint flags);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectMemory(IntPtr data, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualLock(IntPtr address, nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualUnlock(IntPtr address, nuint size);

    public SecureKeyBuffer(ReadOnlySpan<byte> key)
    {
        if (key.Length != 32)
            throw new ArgumentException("La chiave deve contenere 32 byte.", nameof(key));

        _length = key.Length;
        _key = (byte*)NativeMemory.AllocZeroed((nuint)_length);
        if (_key is null)
            throw new OutOfMemoryException();

        var address = (IntPtr)_key;
        try
        {
            if (!VirtualLock(address, (nuint)_length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Blocco della chiave in RAM non riuscito.");

            key.CopyTo(new Span<byte>(_key, _length));
            Protect();
        }
        catch
        {
            CryptographicOperations.ZeroMemory(new Span<byte>(_key, _length));
            if (_key is not null)
            {
                VirtualUnlock(address, (nuint)_length);
                NativeMemory.Free(_key);
                _key = null;
            }
            throw;
        }
    }

    public TResult Use<TResult>(SecureKeyOperation<TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        byte* clearKey = (byte*)NativeMemory.AllocZeroed((nuint)_length);
        if (clearKey is null)
            throw new OutOfMemoryException();

        var address = (IntPtr)clearKey;
        var locked = false;
        try
        {
            if (!VirtualLock(address, (nuint)_length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Blocco temporaneo della chiave in RAM non riuscito.");

            locked = true;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                Unprotect();
                try
                {
                    new ReadOnlySpan<byte>(_key, _length).CopyTo(new Span<byte>(clearKey, _length));
                }
                finally
                {
                    Protect();
                }
            }

            return operation(new ReadOnlySpan<byte>(clearKey, _length));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(new Span<byte>(clearKey, _length));
            if (locked)
                VirtualUnlock(address, (nuint)_length);
            NativeMemory.Free(clearKey);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            if (_key is not null)
            {
                var address = (IntPtr)_key;
                CryptographicOperations.ZeroMemory(new Span<byte>(_key, _length));
                VirtualUnlock(address, (nuint)_length);
                NativeMemory.Free(_key);
                _key = null;
            }

            _disposed = true;
        }
    }

    private void Protect()
    {
        if (!CryptProtectMemory((IntPtr)_key, (uint)_length, SameProcess))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Protezione della chiave in memoria non riuscita.");
        _isProtected = true;
    }

    private void Unprotect()
    {
        if (_isProtected && !CryptUnprotectMemory((IntPtr)_key, (uint)_length, SameProcess))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Accesso temporaneo alla chiave in memoria non riuscito.");
        _isProtected = false;
    }
}
