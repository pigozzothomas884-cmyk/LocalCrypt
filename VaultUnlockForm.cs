using System.Drawing;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace LocalCrypt;

internal enum VaultUnlockAction
{
    None,
    Password,
    WindowsHello,
    RotatePassword,
    Migrate
}

internal sealed class VaultUnlockForm : Form
{
    private readonly TextBox _password = new();
    private readonly TextBox _recoveryKey = new();
    private readonly TextBox _newPassword = new();
    private readonly TextBox _confirmPassword = new();
    private byte[]? _secret;
    private byte[]? _replacementPassword;

    public VaultUnlockAction Action { get; private set; }
    public bool RecoveryKeyMode { get; private set; }

    public VaultUnlockForm(
        VaultCatalogEntry entry,
        bool hasWindowsHello,
        bool canMigrate,
        bool migrationMode = false)
    {
        Text = $"Sblocca — {VaultCrypto.GetVaultName(entry.FolderPath)}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ClientSize = new Size(560, 485);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = SystemFonts.MessageBoxFont;

        var title = new Label
        {
            Text = VaultCrypto.GetVaultName(entry.FolderPath),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Location = new Point(18, 16)
        };
        var path = new Label
        {
            Text = entry.FolderPath,
            AutoEllipsis = true,
            Location = new Point(18, 42),
            Size = new Size(520, 20),
            ForeColor = Color.DimGray
        };

        var tabs = new TabControl
        {
            Location = new Point(18, 72),
            Size = new Size(524, 350)
        };
        tabs.TabPages.Add(CreatePasswordPage(canMigrate, migrationMode));
        if (hasWindowsHello && !migrationMode)
            tabs.TabPages.Add(CreateHelloPage());
        tabs.TabPages.Add(CreateRecoveryPage(canMigrate));

        var cancel = new Button
        {
            Text = "Annulla",
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Location = new Point(450, 438)
        };
        Controls.AddRange(new Control[] { title, path, tabs, cancel });
        CancelButton = cancel;
        FormClosed += (_, _) => ClearInputs();
    }

    public byte[] TakeSecret()
    {
        var result = _secret ?? Array.Empty<byte>();
        _secret = null;
        return result;
    }

    public byte[] TakeReplacementPassword()
    {
        var result = _replacementPassword ?? Array.Empty<byte>();
        _replacementPassword = null;
        return result;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearInputs();
            if (_secret is not null)
                CryptographicOperations.ZeroMemory(_secret);
            if (_replacementPassword is not null)
                CryptographicOperations.ZeroMemory(_replacementPassword);
        }

        base.Dispose(disposing);
    }

    private TabPage CreatePasswordPage(bool canMigrate, bool migrationMode)
    {
        var page = new TabPage("Password");
        page.Controls.Add(new Label
        {
            Text = "Inserisci la password principale del volume.",
            AutoSize = true,
            Location = new Point(16, 18)
        });
        ConfigureSecretBox(_password, "Password", 16, 50, masked: true);
        page.Controls.Add(_password);

        var unlock = CreateButton(migrationMode && canMigrate ? "Crea copia v3" : "Sblocca");
        unlock.Location = new Point(16, 96);
        unlock.Click += (_, _) => CompleteSecret(
            _password,
            migrationMode && canMigrate ? VaultUnlockAction.Migrate : VaultUnlockAction.Password,
            recoveryKey: false);
        page.Controls.Add(unlock);

        if (canMigrate && !migrationMode)
        {
            var migrate = CreateButton("Crea copia v3...");
            migrate.Location = new Point(116, 96);
            migrate.Click += (_, _) => CompleteSecret(_password, VaultUnlockAction.Migrate, recoveryKey: false);
            page.Controls.Add(migrate);
        }

        return page;
    }

    private TabPage CreateHelloPage()
    {
        var page = new TabPage("Windows Hello");
        page.Controls.Add(new Label
        {
            Text = "Conferma la richiesta di Windows Hello per sbloccare questo volume.",
            AutoSize = true,
            Location = new Point(16, 18)
        });

        var unlock = CreateButton("Sblocca con Windows Hello");
        unlock.Location = new Point(16, 58);
        unlock.Click += (_, _) => Complete(VaultUnlockAction.WindowsHello, recoveryKey: false);
        page.Controls.Add(unlock);

        return page;
    }

    private TabPage CreateRecoveryPage(bool canMigrate)
    {
        var page = new TabPage("Recupero / password");
        page.Controls.Add(new Label
        {
            Text = "Chiave di recupero",
            AutoSize = true,
            Location = new Point(16, 14)
        });
        ConfigureSecretBox(_recoveryKey, "Chiave di recupero", 16, 36, masked: true);
        page.Controls.Add(_recoveryKey);

        page.Controls.Add(new Label
        {
            Text = "Nuova password (almeno 6 caratteri)",
            AutoSize = true,
            Location = new Point(16, 76)
        });
        ConfigureSecretBox(_newPassword, "Nuova password", 16, 98, masked: true);
        page.Controls.Add(_newPassword);

        page.Controls.Add(new Label
        {
            Text = "Conferma nuova password",
            AutoSize = true,
            Location = new Point(16, 138)
        });
        ConfigureSecretBox(_confirmPassword, "Conferma password", 16, 160, masked: true);
        page.Controls.Add(_confirmPassword);

        page.Controls.Add(new Label
        {
            Text = "La modifica invalida la vecchia chiave di recupero e ne genera una nuova.",
            AutoSize = false,
            Location = new Point(16, 202),
            Size = new Size(460, 32),
            ForeColor = Color.DarkRed,
            TextAlign = ContentAlignment.MiddleLeft
        });

        var change = CreateButton("Cambia password");
        change.Location = new Point(16, 244);
        change.Click += (_, _) => RotatePassword();
        page.Controls.Add(change);

        if (canMigrate)
        {
            var migrate = CreateButton("Crea copia v3...");
            migrate.Location = new Point(164, 244);
            migrate.Click += (_, _) => CompleteSecret(_recoveryKey, VaultUnlockAction.Migrate, recoveryKey: true);
            page.Controls.Add(migrate);
        }

        return page;
    }

    private void CompleteSecret(TextBox input, VaultUnlockAction action, bool recoveryKey)
    {
        var secret = SecureTextInput.ReadUtf8AndClear(input, out _);
        if (secret.Length == 0)
        {
            CryptographicOperations.ZeroMemory(secret);
            MessageBox.Show(this, "Inserisci la credenziale richiesta.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _secret = secret;
        Action = action;
        RecoveryKeyMode = recoveryKey;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void Complete(VaultUnlockAction action, bool recoveryKey)
    {
        Action = action;
        RecoveryKeyMode = recoveryKey;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void RotatePassword()
    {
        var recoveryKey = SecureTextInput.ReadUtf8AndClear(_recoveryKey, out _);
        var password = SecureTextInput.ReadUtf8AndClear(_newPassword, out var passwordLength);
        var confirmation = SecureTextInput.ReadUtf8AndClear(_confirmPassword, out var confirmationLength);
        try
        {
            if (recoveryKey.Length == 0)
            {
                MessageBox.Show(this, "Inserisci la chiave di recupero.", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (passwordLength < 6 || confirmationLength < 6)
            {
                MessageBox.Show(this, "La password deve contenere almeno 6 caratteri.", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!CryptographicOperations.FixedTimeEquals(password, confirmation))
            {
                MessageBox.Show(this, "Le password inserite non corrispondono.", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _secret = recoveryKey;
            recoveryKey = Array.Empty<byte>();
            _replacementPassword = password;
            password = Array.Empty<byte>();
            Action = VaultUnlockAction.RotatePassword;
            RecoveryKeyMode = true;
            DialogResult = DialogResult.OK;
            Close();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryKey);
            CryptographicOperations.ZeroMemory(password);
            CryptographicOperations.ZeroMemory(confirmation);
        }
    }

    private void ClearInputs()
    {
        _password.Clear();
        _recoveryKey.Clear();
        _newPassword.Clear();
        _confirmPassword.Clear();
    }

    private static void ConfigureSecretBox(TextBox textBox, string placeholder, int x, int y, bool masked)
    {
        textBox.PlaceholderText = placeholder;
        textBox.UseSystemPasswordChar = masked;
        textBox.Location = new Point(x, y);
        textBox.Width = 460;
    }

    private static Button CreateButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.White,
        Padding = new Padding(8, 4, 8, 4)
    };
}
