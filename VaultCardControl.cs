using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace LocalCrypt;

public sealed class VaultCardControl : UserControl
{
    private readonly Label _name = new();
    private readonly Label _path = new();
    private readonly Label _drive = new();
    private readonly Label _status = new();
    private readonly Button _unlock = new();
    private readonly Button _lock = new();
    private readonly Button _migrateLegacy = new();
    private readonly Button _remove = new();
    private bool _isLegacy;
    private string? _availabilityError;
    private DateTime _metadataStamp = DateTime.MinValue;
    private bool _metadataCached;

    public VaultCatalogEntry Entry { get; }

    public event Action<VaultCardControl>? UnlockRequested;
    public event Action<VaultCardControl>? LegacyMigrationRequested;
    public event Action<VaultCardControl>? RelinkRequested;
    public event Action<VaultCardControl>? LockRequested;
    public event Action<VaultCardControl>? RemoveRequested;

    public VaultCardControl(VaultCatalogEntry entry)
    {
        Entry = entry;
        RefreshAvailability();
        AutoSize = false;
        Height = 122;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(12);
        BackColor = Color.White;
        BorderStyle = BorderStyle.FixedSingle;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _name.Text = VaultCrypto.GetVaultName(entry.FolderPath);
        _name.Font = new Font(SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, FontStyle.Bold);
        _name.AutoEllipsis = true;
        _name.Dock = DockStyle.Fill;
        layout.Controls.Add(_name, 0, 0);

        _drive.Text = entry.DriveLetter;
        _drive.AutoSize = true;
        _drive.TextAlign = ContentAlignment.MiddleRight;
        _drive.Margin = new Padding(12, 3, 3, 3);
        layout.Controls.Add(_drive, 1, 0);

        _path.Text = entry.FolderPath;
        _path.ForeColor = Color.DimGray;
        _path.AutoEllipsis = true;
        _path.Dock = DockStyle.Fill;
        layout.Controls.Add(_path, 0, 1);
        layout.SetColumnSpan(_path, 2);

        var actions = new FlowLayoutPanel
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _status.AutoSize = true;
        _status.Margin = new Padding(3, 8, 12, 0);
        actions.Controls.Add(_status);

        ConfigureButton(_unlock, "Sblocca");
        _unlock.Click += (_, _) => RequestUnlock();
        actions.Controls.Add(_unlock);

        ConfigureButton(_lock, "Blocca ora");
        _lock.Visible = false;
        _lock.Click += (_, _) => LockRequested?.Invoke(this);
        actions.Controls.Add(_lock);

        ConfigureButton(_migrateLegacy, "Crea copia v3...");
        _migrateLegacy.Visible = _isLegacy;
        _migrateLegacy.Click += (_, _) => LegacyMigrationRequested?.Invoke(this);
        actions.Controls.Add(_migrateLegacy);

        ConfigureButton(_remove, "Rimuovi");
        _remove.Click += (_, _) => RemoveRequested?.Invoke(this);
        actions.Controls.Add(_remove);

        layout.Controls.Add(actions, 0, 2);
        layout.SetColumnSpan(actions, 2);
        Controls.Add(layout);

        DoubleClick += (_, _) => RequestUnlock();
        layout.DoubleClick += (_, _) => RequestUnlock();
        actions.DoubleClick += (_, _) => RequestUnlock();
        _name.DoubleClick += (_, _) => RequestUnlock();
        _path.DoubleClick += (_, _) => RequestUnlock();
        _drive.DoubleClick += (_, _) => RequestUnlock();
        _status.DoubleClick += (_, _) => RequestUnlock();
    }

    public void UpdateState(MountedVault? mountedVault)
    {
        RefreshAvailability();
        _drive.Text = Entry.DriveLetter;
        _unlock.Visible = mountedVault is null;
        _unlock.Text = _availabilityError is null ? "Sblocca" : "Individua vault...";
        _lock.Visible = mountedVault is not null;
        _migrateLegacy.Visible = mountedVault is null && _availabilityError is null && _isLegacy;
        _remove.Visible = mountedVault is null;

        if (mountedVault is null)
        {
            _status.Text = _availabilityError ?? "Bloccato";
            return;
        }

        if (mountedVault.LastSyncError is not null)
            _status.Text = $"Errore di scrittura — il volume resta montato: {mountedVault.LastSyncError.Message}";
        else if (mountedVault.IsPendingLock)
            _status.Text = $"Chiusura al termine dei file… ({mountedVault.ActiveOperations} operazioni)";
        else
            _status.Text = $"Sbloccato — blocco automatico tra {mountedVault.AutoLockRemaining:mm\\:ss}";
    }

    private static void ConfigureButton(Button button, string text)
    {
        button.Text = text;
        button.AutoSize = true;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = Color.White;
        button.FlatAppearance.BorderColor = Color.FromArgb(220, 224, 230);
        button.Margin = new Padding(3, 2, 3, 2);
    }

    private void RequestUnlock()
    {
        if (_unlock.Visible)
        {
            if (_availabilityError is null)
                UnlockRequested?.Invoke(this);
            else
                RelinkRequested?.Invoke(this);
        }
    }

    private void RefreshAvailability()
    {
        if (!VaultCrypto.IsVault(Entry.FolderPath))
        {
            _isLegacy = false;
            _metadataCached = false;
            _availabilityError = "Cartella vault non trovata — individua di nuovo la cartella.";
            return;
        }

        try
        {
            var metadataPath = Path.Combine(Entry.FolderPath, VaultCrypto.MetaFileName);
            var stamp = File.GetLastWriteTimeUtc(metadataPath);
            if (_metadataCached && stamp == _metadataStamp)
            {
                _availabilityError = null;
                return;
            }

            _isLegacy = VaultCrypto.ReadMetadata(Entry.FolderPath).FormatVersion < 3;
            _availabilityError = null;
            _metadataStamp = stamp;
            _metadataCached = true;
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or JsonException
                                   or System.Security.Cryptography.CryptographicException
                                   or InvalidDataException)
        {
            _metadataCached = false;
            _availabilityError = $"Metadati vault non leggibili — {ex.Message}";
        }
    }
}
