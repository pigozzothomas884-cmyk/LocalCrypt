using DokanNet;
using DokanNet.Logging;

namespace LocalCrypt;

public sealed class DokanHost : IDisposable
{
    private readonly Dokan _dokan;
    private bool _disposed;

    private DokanHost(Dokan dokan) => _dokan = dokan;

    public static bool TryCreate(out DokanHost? host, out string? error)
    {
        host = null;
        error = null;
        Dokan? dokan = null;

        try
        {
            dokan = new Dokan(new NullLogger());
            if (dokan.DriverVersion == 0)
            {
                error = "Il driver Dokan non è installato o non è disponibile. Reinstalla LocalCrypt scegliendo Dokany, oppure installalo dal sito ufficiale: https://dokan-dev.github.io/, quindi riavvia LocalCrypt.";
                dokan.Dispose();
                return false;
            }

            host = new DokanHost(dokan);
            return true;
        }
        catch (DllNotFoundException ex)
        {
            error = $"Il runtime Dokan non è installato o non è disponibile: {ex.Message}";
            dokan?.Dispose();
            return false;
        }
        catch (DokanException ex)
        {
            error = $"Impossibile inizializzare Dokan: {ex.Message}";
            dokan?.Dispose();
            return false;
        }
        catch (BadImageFormatException ex)
        {
            error = $"Il runtime Dokan ha un'architettura incompatibile: {ex.Message}";
            dokan?.Dispose();
            return false;
        }
    }

    internal DokanInstance Mount(string driveLetter, IDokanOperations operations)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var builder = new DokanInstanceBuilder(_dokan)
            .ConfigureLogger(() => new NullLogger())
            .ConfigureOptions(options =>
            {
                options.MountPoint = driveLetter + "\\";
                options.Options = DokanOptions.FixedDrive | DokanOptions.CurrentSession;
                options.TimeOut = TimeSpan.FromSeconds(20);
            });

        return builder.Build(operations);
    }

    internal bool Unmount(string driveLetter) =>
        !_disposed && _dokan.RemoveMountPoint(driveLetter + "\\");

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _dokan.Dispose();
    }
}
