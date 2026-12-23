using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;
using System.Windows.Forms;

namespace LocalCrypt;

internal static class Program
{
    private const string PipeName = "CiaoDev_LocalCrypt_ControlPipe";
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    private static void Main(string[] args)
    {
        var isLockCommand = args.Any(argument =>
            argument.Equals("--lock", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, "Local\\CiaoDev_LocalCrypt_SingleInstance", out var createdNew);
        if (!createdNew)
        {
            SendIpcCommand(isLockCommand ? "LOCK" : "SHOW");
            return;
        }

        if (isLockCommand)
            return;

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowUnexpectedError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            ShowUnexpectedError(e.ExceptionObject as Exception);

        DokanHost.TryCreate(out var host, out var runtimeError);
        if (runtimeError is not null)
        {
            MessageBox.Show(runtimeError, "LocalCrypt — Dokan non disponibile",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            host?.Dispose();
            return;
        }

        try
        {
            Application.Run(new MainForm(PipeName, host, null));
        }
        catch (Exception ex)
        {
            ShowUnexpectedError(ex);
            host?.Dispose();
        }
        GC.KeepAlive(_singleInstanceMutex);
    }

    private static void ShowUnexpectedError(Exception? exception)
    {
        try
        {
            MessageBox.Show(
                $"Si è verificato un errore imprevisto in LocalCrypt.\n\n{exception?.Message}\n\n" +
                "Se la finestra resta aperta, controlla i volumi montati. Se l'errore si ripete, chiudi e riapri LocalCrypt.",
                "LocalCrypt",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Se anche il messaggio fallisce non c'è altro modo di avvisare l'utente.
        }
    }

    private static void SendIpcCommand(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1200);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(command);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.TraceError($"LocalCrypt IPC command failed: {ex.Message}");
        }
    }
}

public sealed class MainForm : Form
{
    private const int WmQueryEndSession = 0x0011;
    private const int WmEndSession = 0x0016;

    private readonly string _pipeName;
    private readonly DokanHost? _dokanHost;
    private readonly string? _dokanError;
    private readonly VaultCatalog _catalog = new();
    private readonly Dictionary<string, MountedVault> _mounted = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _mountedLock = new();
    private readonly NotifyIcon _trayIcon;
    private readonly FlowLayoutPanel _vaultCards;
    private readonly Dictionary<string, VaultCardControl> _vaultCardsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Label _emptyVaults;
    private readonly Label _createFolderPath;
    private readonly TextBox _vaultName;
    private readonly TextBox _masterPassword;
    private readonly ComboBox _driveLetter;
    private readonly CheckBox _encryptExistingFolder;
    private readonly CheckBox _enableHello;
    private readonly Label _helloStatus;
    private readonly Label _runtimeStatus;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private string _newVaultFolder = "";
    private string _newVaultParentFolder = "";
    private int _shutdownStarted;

    public MainForm(string pipeName, DokanHost? dokanHost, string? dokanError)
    {
        _pipeName = pipeName;
        _dokanHost = dokanHost;
        _dokanError = dokanError;
        Text = "LocalCrypt";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Shield;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(840, 680);
        MinimumSize = new Size(680, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Font = SystemFonts.MessageBoxFont;
        BackColor = Color.FromArgb(248, 249, 251);

        _trayIcon = new NotifyIcon
        {
            Icon = Icon,
            Text = "LocalCrypt",
            Visible = true,
            ContextMenuStrip = CreateTrayMenu()
        };
        _trayIcon.DoubleClick += (_, _) => RestoreWindow();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(24),
            ColumnCount = 1,
            RowCount = 3
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(CreateHeader(), 0, 0);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var homeTab = new TabPage("I miei volumi");
        var createTab = new TabPage("Nuovo volume");
        _vaultCards = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(12),
            BackColor = Color.White
        };
        var vaultListArea = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        _emptyVaults = new Label
        {
            Text = "Nessun volume aggiunto.\r\nUsa “Aggiungi vault esistente...” per selezionare un vault.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.DimGray,
            Visible = false
        };
        vaultListArea.Controls.Add(_vaultCards);
        vaultListArea.Controls.Add(_emptyVaults);

        var homeButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(12),
            BackColor = Color.White
        };
        var addExisting = CreateButton("Aggiungi vault esistente...");
        addExisting.Click += (_, _) => AddExistingVault();
        homeButtons.Controls.Add(addExisting);
        homeButtons.Controls.Add(new Label
        {
            Text = "Doppio clic su un volume per aprire le opzioni di sblocco.",
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(12, 9, 3, 3)
        });

        var homeLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        homeLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        homeLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        homeLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        homeLayout.Controls.Add(homeButtons, 0, 0);
        homeLayout.Controls.Add(vaultListArea, 0, 1);
        homeTab.Controls.Add(homeLayout);
        _vaultCards.SizeChanged += (_, _) => ResizeVaultCards();

        _newVaultParentFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "LocalCrypt");
        _newVaultFolder = _newVaultParentFolder;
        _createFolderPath = new Label
        {
            Text = "",
            AutoSize = true,
            MaximumSize = new Size(720, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 10, 3, 10)
        };
        _vaultName = new TextBox { Text = "Nuovo volume", PlaceholderText = "Nome del volume", Width = 360 };
        _vaultName.TextChanged += (_, _) => UpdateNewVaultPathPreview();
        _masterPassword = new TextBox
        {
            PlaceholderText = "Master password (min. 6 caratteri)",
            UseSystemPasswordChar = true,
            Width = 360
        };
        _driveLetter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 90
        };
        _driveLetter.Items.AddRange(Enumerable.Range('A', 26)
            .Select(letter => $"{(char)letter}:")
            .Cast<object>()
            .ToArray());
        var availableDrive = FindAvailableDriveLetter();
        _driveLetter.SelectedItem = availableDrive ?? _driveLetter.Items[0];
        _enableHello = new CheckBox
        {
            Text = "Abilita Windows Hello / TPM su questo dispositivo",
            AutoSize = true,
            Enabled = false
        };
        _encryptExistingFolder = new CheckBox
        {
            Text = "Cifra sul posto una cartella esistente",
            AutoSize = true
        };
        _helloStatus = new Label { AutoSize = true, ForeColor = Color.DimGray };

        var createLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(24),
            ColumnCount = 1,
            RowCount = 9,
            BackColor = Color.White
        };
        createLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        createLayout.Controls.Add(new Label
        {
            Text = "Crea un vault cifrato senza estrarre file in chiaro su disco.",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(3, 3, 3, 12)
        }, 0, 0);
        var folderRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        var chooseFolder = CreateButton("Scegli cartella padre...");
        chooseFolder.Click += (_, _) => ChooseNewVaultFolder();
        folderRow.Controls.Add(chooseFolder);
        folderRow.Controls.Add(_createFolderPath);
        createLayout.Controls.Add(folderRow, 0, 1);
        _encryptExistingFolder.CheckedChanged += (_, _) =>
        {
            if (_encryptExistingFolder.Checked)
            {
                _newVaultFolder = "";
                chooseFolder.Text = "Scegli cartella da cifrare...";
                _createFolderPath.Text = "Seleziona una cartella esistente da cifrare sul posto.";
            }
            else
            {
                _newVaultFolder = _newVaultParentFolder;
                chooseFolder.Text = "Scegli cartella padre...";
                UpdateNewVaultPathPreview();
            }
        };
        createLayout.Controls.Add(_encryptExistingFolder, 0, 2);
        createLayout.Controls.Add(new Label { Text = "Nome del volume", AutoSize = true }, 0, 3);
        createLayout.Controls.Add(_vaultName, 0, 4);
        createLayout.Controls.Add(new Label { Text = "Master password", AutoSize = true }, 0, 5);
        createLayout.Controls.Add(_masterPassword, 0, 6);
        var driveRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        driveRow.Controls.Add(new Label { Text = "Lettera unità", AutoSize = true, Margin = new Padding(3, 7, 10, 3) });
        driveRow.Controls.Add(_driveLetter);
        createLayout.Controls.Add(driveRow, 0, 7);
        var optionsRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        optionsRow.Controls.Add(_enableHello);
        optionsRow.Controls.Add(_helloStatus);
        var create = CreateButton("Crea e cifra");
        create.Click += async (_, _) => await CreateVaultAsync();
        optionsRow.Controls.Add(create);
        createLayout.Controls.Add(optionsRow, 0, 8);
        createTab.Controls.Add(createLayout);
        tabs.TabPages.Add(homeTab);
        tabs.TabPages.Add(createTab);
        root.Controls.Add(tabs, 0, 1);

        _runtimeStatus = new Label
        {
            Text = _dokanError ?? "Filesystem virtuale pronto.",
            AutoSize = true,
            ForeColor = _dokanError is null ? Color.DimGray : Color.DarkRed,
            Padding = new Padding(2, 10, 2, 0)
        };
        root.Controls.Add(_runtimeStatus, 0, 2);
        Controls.Add(root);
        UpdateNewVaultPathPreview();

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _refreshTimer.Tick += (_, _) => RefreshCards();
        _refreshTimer.Start();

        Shown += async (_, _) =>
        {
            StartIpcListener();
            if (_catalog.LoadError is not null)
            {
                MessageBox.Show(this, _catalog.LoadError, "LocalCrypt — catalogo volumi",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            await CheckHelloSupportAsync();
            RefreshCards();
        };
        FormClosing += OnFormClosing;
        FormClosed += (_, _) =>
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _dokanHost?.Dispose();
        };

        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private static Control CreateHeader()
    {
        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = false,
            Padding = new Padding(0, 0, 0, 18)
        };
        header.Controls.Add(new PictureBox
        {
            Size = new Size(38, 38),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = (Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Shield).ToBitmap()
        });
        header.Controls.Add(new Label
        {
            Text = "LocalCrypt",
            AutoSize = true,
            Font = new Font(SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, FontStyle.Bold),
            Margin = new Padding(12, 8, 3, 3)
        });
        return header;
    }

    private ContextMenuStrip CreateTrayMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        menu.Items.Add("Apri", null, (_, _) => RestoreWindow());
        menu.Items.Add("Blocca tutti i volumi", null, (_, _) => LockAll());
        menu.Items.Add("Esci", null, (_, _) =>
        {
            ShutdownNow();
            Application.Exit();
        });
        return menu;
    }

    private static Button CreateButton(string text)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            Padding = new Padding(8, 4, 8, 4)
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(220, 224, 230);
        return button;
    }

    private async Task CheckHelloSupportAsync()
    {
        try
        {
            var supported = await WindowsHelloService.IsSupportedAsync();
            _enableHello.Enabled = supported;
            _helloStatus.Text = supported ? "Disponibile" : "Non configurato su questo dispositivo";
        }
        catch (Exception ex)
        {
            _enableHello.Enabled = false;
            _helloStatus.Text = "Windows Hello non disponibile";
            Trace.TraceError($"Windows Hello capability check failed: {ex}");
        }
    }

    private void StartIpcListener()
    {
        _ = Task.Run(async () =>
        {
            while (Volatile.Read(ref _shutdownStarted) == 0)
            {
                try
                {
                    using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server);
                    var command = await reader.ReadLineAsync();
                    if (command == "LOCK")
                        InvokeOnUiThread(LockAll);
                    else if (command == "SHOW")
                        InvokeOnUiThread(RestoreWindow);
                }
                catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException
                                           or InvalidOperationException)
                {
                    // ObjectDisposedException deriva da InvalidOperationException.
                    if (Volatile.Read(ref _shutdownStarted) != 0)
                        return;
                    Trace.TraceError($"LocalCrypt IPC listener failed: {ex.Message}");
                    await Task.Delay(200);
                }
            }
        });
    }

    private void InvokeOnUiThread(Action action)
    {
        if (IsDisposed)
            return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
    }

    private void ChooseNewVaultFolder()
    {
        var fallbackPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var initialPath = Directory.Exists(_newVaultFolder) ? _newVaultFolder : fallbackPath;
        using var dialog = new FolderBrowserDialog
        {
            Description = _encryptExistingFolder.Checked
                ? "Seleziona la cartella esistente da cifrare sul posto."
                : "Seleziona la cartella in cui LocalCrypt creerà il nuovo vault."
        };
        if (Directory.Exists(initialPath))
            dialog.SelectedPath = initialPath;
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        _newVaultFolder = dialog.SelectedPath;
        if (!_encryptExistingFolder.Checked)
            _newVaultParentFolder = _newVaultFolder;
        if (VaultCrypto.IsVault(_newVaultFolder))
            _vaultName.Text = VaultCrypto.GetVaultName(_newVaultFolder);
        UpdateNewVaultPathPreview();
    }

    private void UpdateNewVaultPathPreview()
    {
        if (_encryptExistingFolder.Checked)
        {
            _createFolderPath.Text = string.IsNullOrWhiteSpace(_newVaultFolder)
                ? "Seleziona una cartella esistente da cifrare sul posto."
                : _newVaultFolder;
            return;
        }

        var volumeName = string.IsNullOrWhiteSpace(_vaultName.Text)
            ? "Nuovo volume"
            : _vaultName.Text.Trim();
        _createFolderPath.Text = Path.Combine(_newVaultFolder, volumeName);
    }

    private async Task CreateVaultAsync()
    {
        try
        {
            await CreateVaultCoreAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile creare il vault:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task CreateVaultCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(_newVaultFolder)
            || (_encryptExistingFolder.Checked && !Directory.Exists(_newVaultFolder)))
        {
            MessageBox.Show(_encryptExistingFolder.Checked
                    ? "Seleziona una cartella esistente da cifrare."
                    : "Seleziona la cartella padre in cui creare il vault.",
                "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var vaultName = string.IsNullOrWhiteSpace(_vaultName.Text)
            ? "Nuovo volume"
            : _vaultName.Text.Trim();
        if (vaultName is "." or ".."
            || vaultName.EndsWith(".", StringComparison.Ordinal)
            || vaultName.EndsWith(" ", StringComparison.Ordinal)
            || vaultName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show("Scegli un nome volume valido, senza caratteri riservati o punti/spazi finali.",
                "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var selectedFolder = Path.GetFullPath(_newVaultFolder);
        if (VaultCrypto.IsVault(selectedFolder))
        {
            var existingDrive = _driveLetter.SelectedItem?.ToString() ?? "V:";
            if (IsDriveInUse(existingDrive))
            {
                MessageBox.Show($"L'unità {existingDrive} è già assegnata a un vault registrato.",
                    "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _catalog.AddOrUpdate(selectedFolder, existingDrive);
            _masterPassword.Clear();
            RefreshCards();
            MessageBox.Show("Vault aggiunto alla Home.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var vaultFolder = _encryptExistingFolder.Checked
            ? selectedFolder
            : Path.Combine(selectedFolder, vaultName);
        if (VaultCrypto.IsVault(vaultFolder))
        {
            var existingDrive = _driveLetter.SelectedItem?.ToString() ?? "V:";
            if (IsDriveInUse(existingDrive))
            {
                MessageBox.Show($"L'unità {existingDrive} è già assegnata a un vault registrato.",
                    "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _catalog.AddOrUpdate(vaultFolder, existingDrive);
            _masterPassword.Clear();
            RefreshCards();
            MessageBox.Show("Vault aggiunto alla Home.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var hasItems = Directory.Exists(vaultFolder)
            && Directory.EnumerateFileSystemEntries(vaultFolder).Any();
        if (hasItems && !_encryptExistingFolder.Checked)
        {
            MessageBox.Show(
                "Esiste già una cartella con questo nome e contiene file. Scegli un altro nome oppure seleziona esplicitamente “Cifra sul posto una cartella esistente”.",
                "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var drive = _driveLetter.SelectedItem?.ToString() ?? "V:";
        if (IsDriveInUse(drive))
        {
            MessageBox.Show($"L'unità {drive} è già assegnata a un vault registrato.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var password = SecureTextInput.ReadUtf8AndClear(_masterPassword, out var characterCount, trim: false);
        if (characterCount < 6)
        {
            CryptographicOperations.ZeroMemory(password);
            MessageBox.Show("La password deve contenere almeno 6 caratteri.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (hasItems && MessageBox.Show(
                "I file presenti verranno cifrati sul posto e rimossi in chiaro dalla cartella. Continuare?",
                "LocalCrypt",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            CryptographicOperations.ZeroMemory(password);
            return;
        }

        string? credentialName = null;
        var helloCredentialCreated = false;
        var metadataCreated = false;
        string? recoveryKey = null;
        try
        {
            if (_enableHello.Checked)
            {
                credentialName = await WindowsHelloService.CreateCredentialAsync();
                helloCredentialCreated = true;
            }

            recoveryKey = VaultCrypto.CreateVault(
                vaultFolder,
                vaultName,
                password,
                _enableHello.Checked,
                credentialName,
                encryptExistingItems: hasItems);
            metadataCreated = true;

            _catalog.AddOrUpdate(vaultFolder, drive);
            RefreshCards();
            ShowRecoveryKey(recoveryKey, vaultName);
        }
        catch (Exception ex)
        {
            if (helloCredentialCreated && !metadataCreated && credentialName is not null)
            {
                try { await WindowsHelloService.DeleteCredentialAsync(credentialName); }
                catch (Exception deleteError) { Trace.TraceError($"Credential cleanup failed: {deleteError}"); }
            }
            MessageBox.Show($"Impossibile creare il vault:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
        }
    }

    private void AddExistingVault()
    {
        using var dialog = new FolderBrowserDialog { Description = "Seleziona una cartella che contiene un vault LocalCrypt." };
        if (dialog.ShowDialog(this) != DialogResult.OK || !VaultCrypto.IsVault(dialog.SelectedPath))
        {
            if (dialog.SelectedPath.Length > 0)
                MessageBox.Show("La cartella selezionata non contiene un vault LocalCrypt.", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var drive = FindAvailableDriveLetter();
        if (drive is null)
        {
            MessageBox.Show("Non sono disponibili lettere tra A: e Z:.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _catalog.AddOrUpdate(dialog.SelectedPath, drive);
        RefreshCards();
    }

    private void RelinkVault(VaultCatalogEntry entry)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Seleziona la cartella che contiene questo vault LocalCrypt."
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        if (!VaultCrypto.IsVault(dialog.SelectedPath))
        {
            MessageBox.Show("La cartella selezionata non contiene un vault LocalCrypt.",
                "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var oldPath = entry.FolderPath;
        try
        {
            _catalog.Relink(entry, dialog.SelectedPath);
            if (_vaultCardsByPath.Remove(oldPath, out var oldCard))
            {
                _vaultCards.Controls.Remove(oldCard);
                oldCard.Dispose();
            }

            RefreshCards();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile ricollegare il vault:\n{ex.Message}",
                "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenVaultUnlock(VaultCatalogEntry entry, bool migrationMode = false)
    {
        try
        {
            var metadata = VaultCrypto.ReadMetadata(entry.FolderPath);
            using var dialog = new VaultUnlockForm(
                entry,
                VaultCrypto.HasTpmWrapper(entry.FolderPath),
                canMigrate: metadata.FormatVersion < 3,
                migrationMode: migrationMode);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            switch (dialog.Action)
            {
                case VaultUnlockAction.Password:
                    HandlePasswordUnlock(entry, dialog.TakeSecret(), isRecoveryKey: false);
                    break;
                case VaultUnlockAction.WindowsHello:
                    _ = HandleHelloUnlock(entry);
                    break;
                case VaultUnlockAction.RotatePassword:
                    HandlePasswordReset(entry, dialog.TakeSecret(), dialog.TakeReplacementPassword());
                    break;
                case VaultUnlockAction.Migrate:
                    HandleLegacyMigration(entry, dialog.TakeSecret(), dialog.RecoveryKeyMode);
                    break;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile aprire il vault:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void HandlePasswordUnlock(VaultCatalogEntry entry, byte[] secret, bool isRecoveryKey)
    {
        try
        {
            var masterKey = VaultCrypto.UnlockMasterKey(entry.FolderPath, secret, isRecoveryKey);
            try
            {
                MountVault(entry, masterKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(masterKey);
            }
        }
        catch (CryptographicException)
        {
            MessageBox.Show("Credenziali non valide o vault danneggiato.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile sbloccare il volume:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            RefreshCards();
        }
    }

    private async Task HandleHelloUnlock(VaultCatalogEntry entry)
    {
        try
        {
            var metadata = VaultCrypto.ReadMetadata(entry.FolderPath);
            if (string.IsNullOrWhiteSpace(metadata.KeyCredentialName)
                || !await WindowsHelloService.ConfirmUserAsync(metadata.KeyCredentialName))
            {
                MessageBox.Show("Windows Hello non ha autorizzato lo sblocco.", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var masterKey = VaultCrypto.UnlockMasterKeyWithTpm(entry.FolderPath);
            try
            {
                MountVault(entry, masterKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(masterKey);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Sblocco Windows Hello/TPM non riuscito:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            RefreshCards();
        }
    }

    private void HandlePasswordReset(VaultCatalogEntry entry, byte[] recoveryKey, byte[] newPassword)
    {
        try
        {
            var newRecoveryKey = VaultCrypto.ResetPasswordWithRecovery(entry.FolderPath, recoveryKey, newPassword);
            ShowRecoveryKey(
                newRecoveryKey,
                VaultCrypto.GetVaultName(entry.FolderPath),
                previousKeyInvalidated: true);
        }
        catch (CryptographicException)
        {
            MessageBox.Show("Chiave di recupero non valida.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile aggiornare la password:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryKey);
            CryptographicOperations.ZeroMemory(newPassword);
        }
    }

    private void HandleLegacyMigration(VaultCatalogEntry entry, byte[] secret, bool isRecoveryKey)
    {
        byte[]? masterKey = null;
        try
        {
            lock (_mountedLock)
            {
                if (_mounted.ContainsKey(entry.FolderPath))
                {
                    MessageBox.Show("Blocca il vault prima di creare una copia v3.", "LocalCrypt",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            var driveLetter = FindAvailableDriveLetter();
            if (driveLetter is null)
            {
                MessageBox.Show("Non sono disponibili lettere tra A: e Z: per registrare la copia.",
                    "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using var dialog = new FolderBrowserDialog
            {
                Description = "Scegli la cartella in cui creare una copia v3 separata. Il vault originale non verrà modificato.",
                SelectedPath = Path.GetDirectoryName(entry.FolderPath) ?? entry.FolderPath
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            masterKey = VaultCrypto.UnlockMasterKey(entry.FolderPath, secret, isRecoveryKey);
            var destination = VaultCrypto.CreateV3Copy(
                entry.FolderPath,
                dialog.SelectedPath,
                masterKey);
            _catalog.AddOrUpdate(destination, driveLetter);
            RefreshCards();
            MessageBox.Show(
                $"Copia v3 creata; il vault originale è rimasto invariato.\n\n{destination}",
                "LocalCrypt",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (CryptographicException)
        {
            MessageBox.Show("Credenziali non valide o vault legacy danneggiato.", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile creare la copia v3:\n{ex.Message}", "LocalCrypt",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (masterKey is not null)
                CryptographicOperations.ZeroMemory(masterKey);
            RefreshCards();
        }
    }

    private void MountVault(VaultCatalogEntry entry, byte[] masterKey)
    {
        if (Volatile.Read(ref _shutdownStarted) != 0)
            throw new InvalidOperationException("LocalCrypt è in chiusura.");
        if (_dokanHost is null)
            throw new InvalidOperationException(_dokanError ?? "Il driver Dokan non è disponibile.");
        var metadata = VaultCrypto.ReadMetadata(entry.FolderPath);
        if (metadata.FormatVersion < 3
            && MessageBox.Show(
                this,
                "Questo vault legacy non lega crittograficamente il contenuto al percorso. " +
                "Chi può modificare la cartella cifrata potrebbe sostituire o ripristinare file validi. " +
                "La migrazione non è automatica. Vuoi continuare?",
                "Protezione d'integrità ridotta",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        if (DriveInfo.GetDrives().Any(drive =>
                string.Equals(drive.Name.TrimEnd('\\'), entry.DriveLetter, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"L'unità {entry.DriveLetter} è già occupata.");

        lock (_mountedLock)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0)
                throw new InvalidOperationException("LocalCrypt è in chiusura.");
            if (_mounted.ContainsKey(entry.FolderPath))
                return;

        var vault = new MountedVault(
            _dokanHost,
            entry.DriveLetter,
            VaultCrypto.GetVaultName(entry.FolderPath),
            entry.FolderPath,
            masterKey);
        vault.StateChanged += OnVaultStateChanged;
        vault.Locked += OnVaultLocked;
        _mounted.Add(entry.FolderPath, vault);
        }
        try
        {
            Process.Start(new ProcessStartInfo(entry.DriveLetter + "\\") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open mounted volume in Explorer: {ex}");
        }
    }

    private void LockVault(VaultCatalogEntry entry)
    {
        MountedVault? vault;
        lock (_mountedLock)
            _mounted.TryGetValue(entry.FolderPath, out vault);
        if (vault is not null)
            vault.RequestLock();
    }

    private void RemoveVaultFromHome(VaultCatalogEntry entry)
    {
        MountedVault? mounted;
        lock (_mountedLock)
            _mounted.TryGetValue(entry.FolderPath, out mounted);
        if (mounted is not null)
            return;

        var vaultName = VaultCrypto.GetVaultName(entry.FolderPath);
        if (MessageBox.Show(
                this,
                $"Rimuovere “{vaultName}” dalla Home? I file cifrati non verranno eliminati e la lettera {entry.DriveLetter} sarà liberata.",
                "Rimuovi volume",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        try
        {
            _catalog.Remove(entry);
            if (_vaultCardsByPath.Remove(entry.FolderPath, out var card))
            {
                _vaultCards.Controls.Remove(card);
                card.Dispose();
            }
            RefreshCards();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossibile rimuovere il volume dalla Home:\n{ex.Message}",
                "LocalCrypt", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LockAll()
    {
        MountedVault[] vaults;
        lock (_mountedLock)
            vaults = _mounted.Values.ToArray();
        foreach (var vault in vaults)
            vault.RequestLock();
    }

    private void OnVaultStateChanged(MountedVault vault)
    {
        // La Home si aggiorna col timer (1 secondo): le operazioni I/O non caricano la thread UI.
    }

    private void OnVaultLocked(MountedVault vault)
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        InvokeOnUiThread(() =>
        {
            if (IsDisposed)
                return;
            lock (_mountedLock)
                _mounted.Remove(vault.EncryptedFolder);
            RefreshCards();
        });
    }

    private void RefreshCards()
    {
        if (IsDisposed)
            return;

        try
        {
            RefreshCardsCore();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Home refresh failed: {ex}");
        }
    }

    private void RefreshCardsCore()
    {
        foreach (var entry in _catalog.Entries)
        {
            if (!_vaultCardsByPath.TryGetValue(entry.FolderPath, out var card))
            {
                card = new VaultCardControl(entry)
                {
                    Width = Math.Max(560, _vaultCards.ClientSize.Width
                        - _vaultCards.Padding.Horizontal
                        - SystemInformation.VerticalScrollBarWidth)
                };
                card.UnlockRequested += selected => OpenVaultUnlock(selected.Entry);
                card.LegacyMigrationRequested += selected => OpenVaultUnlock(selected.Entry, migrationMode: true);
                card.RelinkRequested += selected => RelinkVault(selected.Entry);
                card.LockRequested += selected => LockVault(selected.Entry);
                card.RemoveRequested += selected => RemoveVaultFromHome(selected.Entry);
                _vaultCardsByPath.Add(entry.FolderPath, card);
                _vaultCards.Controls.Add(card);
            }

            MountedVault? mounted;
            lock (_mountedLock)
                _mounted.TryGetValue(entry.FolderPath, out mounted);
            card.UpdateState(mounted);
        }

        _emptyVaults.Visible = _vaultCardsByPath.Count == 0;
        if (_emptyVaults.Visible)
            _emptyVaults.BringToFront();
    }

    private void ShowRecoveryKey(string recoveryKey, string vaultName, bool previousKeyInvalidated = false)
    {
        using var dialog = new Form
        {
            Text = "Chiave di recupero",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            ClientSize = new Size(520, 200),
            MaximizeBox = false,
            MinimizeBox = false
        };
        var label = new Label
        {
            Text = previousKeyInvalidated
                ? $"Password aggiornata. La vecchia chiave di recupero non è più valida; conserva questa nuova chiave di “{vaultName}” in un luogo separato."
                : $"Conserva la chiave di recupero di “{vaultName}” in un luogo separato.",
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            Location = new Point(16, 16)
        };
        var keyBox = new TextBox
        {
            Text = recoveryKey,
            ReadOnly = true,
            Width = 480,
            Location = new Point(16, 52),
            Font = new Font("Consolas", 10f)
        };
        var copy = CreateButton("Copia");
        copy.Location = new Point(16, 100);
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(recoveryKey);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Impossibile copiare negli appunti:\n{ex.Message}", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var save = CreateButton("Salva...");
        save.Location = new Point(112, 100);
        save.Click += (_, _) =>
        {
            using var dialog = new SaveFileDialog { Filter = "File di testo (*.txt)|*.txt", FileName = "LocalCrypt-Recovery.txt" };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                File.WriteAllText(dialog.FileName, recoveryKey);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Impossibile salvare il file:\n{ex.Message}", "LocalCrypt",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var close = CreateButton("Chiudi");
        close.Location = new Point(416, 100);
        close.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange(new Control[] { label, keyBox, copy, save, close });
        dialog.AcceptButton = close;
        dialog.ShowDialog(this);
        keyBox.Clear();
    }

    private void ResizeVaultCards()
    {
        var width = Math.Max(560, _vaultCards.ClientSize.Width - _vaultCards.Padding.Horizontal
            - SystemInformation.VerticalScrollBarWidth);
        foreach (var card in _vaultCardsByPath.Values)
            card.Width = width;
    }

    private bool IsDriveInUse(string letter) =>
        _catalog.Entries.Any(entry => string.Equals(entry.DriveLetter, letter, StringComparison.OrdinalIgnoreCase))
        || DriveInfo.GetDrives().Any(drive =>
            string.Equals(drive.Name.TrimEnd('\\'), letter, StringComparison.OrdinalIgnoreCase));

    private string? FindAvailableDriveLetter()
    {
        foreach (var letter in Enumerable.Range('A', 26).Select(value => $"{(char)value}:"))
            if (!IsDriveInUse(letter))
                return letter;
        return null;
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            try { BeginInvoke((Action)ShutdownNow); }
            catch (InvalidOperationException) { ShutdownNow(); }
        }
        else
            ShutdownNow();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            MountedVault[] vaults;
            lock (_mountedLock)
                vaults = _mounted.Values.ToArray();
            foreach (var vault in vaults)
                vault.ForceLock();
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing
            && Interlocked.CompareExchange(ref _shutdownStarted, 0, 0) == 0)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        ShutdownNow();
    }

    private void ShutdownNow()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            return;

        _refreshTimer.Stop();
        MountedVault[] vaults;
        lock (_mountedLock)
            vaults = _mounted.Values.ToArray();
        foreach (var vault in vaults)
        {
            try { vault.ForceUnmountAndClear(); }
            catch (Exception ex) { Trace.TraceError($"Shutdown unmount failed: {ex}"); }
        }
        lock (_mountedLock)
            _mounted.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmQueryEndSession)
        {
            ShutdownNow();
            m.Result = new IntPtr(1);
            return;
        }

        if (m.Msg == WmEndSession && m.WParam != IntPtr.Zero)
            ShutdownNow();

        base.WndProc(ref m);
    }
}
