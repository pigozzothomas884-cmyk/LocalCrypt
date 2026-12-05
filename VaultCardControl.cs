using System;
using System.Drawing;
using System.Windows.Forms;

namespace LocalCrypt;

public sealed class VaultCardControl : UserControl
{
    private readonly Label _name = new();
    private readonly Label _path = new();
    private readonly Label _drive = new();
    private readonly Label _status = new();
    private readonly TextBox _secret = new();
    private readonly LinkLabel _recoveryToggle = new();
    private readonly Button _unlockPassword = new();
    private readonly Button _unlockHello = new();
    private readonly Button _lock = new();
    private readonly Button _resetPassword = new();
    private readonly Button _migrateLegacy = new();
    private bool _recoveryMode;

    public VaultCatalogEntry Entry { get; }

    public event Action<VaultCardControl, byte[], bool>? PasswordUnlockRequested;
    public event Action<VaultCardControl, byte[]>? ResetPasswordRequested;
    public event Action<VaultCardControl, byte[], bool>? LegacyMigrationRequested;
    public event Action<VaultCardControl>? HelloUnlockRequested;
    public event Action<VaultCardControl>? LockRequested;

    public VaultCardControl(VaultCatalogEntry entry)
    {
        Entry = entry;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(14);
        BackColor = Color.White;
        BorderStyle = BorderStyle.FixedSingle;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 5,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _name.Font = new Font(SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, FontStyle.Bold);
        _name.AutoSize = true;
        _name.Text = VaultCrypto.GetVaultName(entry.FolderPath);
        layout.Controls.Add(_name, 0, 0);

        _drive.Text = entry.DriveLetter;
        _drive.AutoSize = true;
        _drive.Anchor = AnchorStyles.Right;
        layout.Controls.Add(_drive, 1, 0);

        _path.AutoSize = true;
        _path.MaximumSize = new Size(600, 0);
        _path.ForeColor = Color.DimGray;
        _path.Text = entry.FolderPath;
        layout.Controls.Add(_path, 0, 1);
        layout.SetColumnSpan(_path, 2);

        _status.AutoSize = true;
        _status.Margin = new Padding(3, 10, 3, 8);
        layout.Controls.Add(_status, 0, 2);
        layout.SetColumnSpan(_status, 2);

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = Padding.Empty
        };
        _secret.Width = 210;
        _secret.UseSystemPasswordChar = true;
        _secret.PlaceholderText = "Password";
        actions.Controls.Add(_secret);

        _recoveryToggle.Text = "Usa chiave di recupero";
        _recoveryToggle.AutoSize = true;
        _recoveryToggle.Margin = new Padding(8, 8, 8, 3);
        _recoveryToggle.LinkClicked += (_, _) => ToggleRecoveryMode();
        actions.Controls.Add(_recoveryToggle);

        _resetPassword.Text = "Reimposta password";
        ConfigureButton(_resetPassword);
        _resetPassword.Visible = false;
        _resetPassword.Click += (_, _) => ResetPassword();
        actions.Controls.Add(_resetPassword);

        _migrateLegacy.Text = "Crea copia v3";
        ConfigureButton(_migrateLegacy);
        _migrateLegacy.Visible = VaultCrypto.ReadMetadata(Entry.FolderPath).FormatVersion < 3;
        _migrateLegacy.Click += (_, _) => MigrateLegacy();
        actions.Controls.Add(_migrateLegacy);

        _unlockPassword.Text = "Sblocca con password";
        ConfigureButton(_unlockPassword);
        _unlockPassword.Click += (_, _) => UnlockWithPassword();
        actions.Controls.Add(_unlockPassword);

        _unlockHello.Text = "Windows Hello / TPM";
        ConfigureButton(_unlockHello);
        _unlockHello.Visible = VaultCrypto.HasTpmWrapper(Entry.FolderPath);
        _unlockHello.Click += (_, _) => HelloUnlockRequested?.Invoke(this);
        actions.Controls.Add(_unlockHello);

        _lock.Text = "Blocca ora";
        ConfigureButton(_lock);
        _lock.Click += (_, _) => LockRequested?.Invoke(this);
        actions.Controls.Add(_lock);

        layout.Controls.Add(actions, 0, 3);
        layout.SetColumnSpan(actions, 2);
        Controls.Add(layout);
    }

    public void UpdateState(MountedVault? mountedVault)
    {
        _drive.Text = Entry.DriveLetter;
        _unlockHello.Visible = VaultCrypto.HasTpmWrapper(Entry.FolderPath);
        _lock.Visible = mountedVault is not null;
        _migrateLegacy.Enabled = mountedVault is null;

        if (mountedVault is null)
        {
            _status.Text = "Bloccato";
            _secret.Enabled = true;
            _unlockPassword.Enabled = true;
            _unlockHello.Enabled = true;
            return;
        }

        if (mountedVault.LastSyncError is not null)
            _status.Text = $"Errore di scrittura — il volume resta montato: {mountedVault.LastSyncError.Message}";
        else if (mountedVault.IsPendingLock)
            _status.Text = $"Chiusura al termine dei file… ({mountedVault.ActiveOperations} operazioni)";
        else
            _status.Text = $"Sbloccato — blocco automatico tra {mountedVault.AutoLockRemaining:mm\\:ss}";

        _secret.Enabled = !mountedVault.IsPendingLock;
        _unlockPassword.Enabled = !mountedVault.IsPendingLock;
        _unlockHello.Enabled = !mountedVault.IsPendingLock;
    }

    private void UnlockWithPassword()
    {
        var secret = SecureTextInput.ReadUtf8AndClear(_secret, out _, trim: false);
        if (secret.Length == 0)
        {
            MessageBox.Show("Inserisci la password o la chiave di recupero.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        PasswordUnlockRequested?.Invoke(this, secret, _recoveryMode);
    }

    private void ToggleRecoveryMode()
    {
        _recoveryMode = !_recoveryMode;
        _secret.UseSystemPasswordChar = !_recoveryMode;
        _secret.PlaceholderText = _recoveryMode ? "Chiave di recupero" : "Password";
        _recoveryToggle.Text = _recoveryMode ? "Usa password" : "Usa chiave di recupero";
        _resetPassword.Visible = _recoveryMode;
    }

    private void ResetPassword()
    {
        var recoveryKey = SecureTextInput.ReadUtf8AndClear(_secret, out _, trim: false);
        if (recoveryKey.Length == 0)
        {
            MessageBox.Show("Inserisci prima la chiave di recupero.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ResetPasswordRequested?.Invoke(this, recoveryKey);
    }

    private void MigrateLegacy()
    {
        var secret = SecureTextInput.ReadUtf8AndClear(_secret, out _, trim: false);
        if (secret.Length == 0)
        {
            MessageBox.Show("Inserisci la password o la chiave di recupero per creare la copia v3.",
                "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        LegacyMigrationRequested?.Invoke(this, secret, _recoveryMode);
    }

    private static void ConfigureButton(Button button)
    {
        button.AutoSize = true;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Color.FromArgb(220, 220, 225);
    }
}
