# LocalCrypt

[Italiano](#italiano) | [English](#english)

---

<a id="italiano"></a>
## Italiano

LocalCrypt è un'applicazione per Windows (system tray, .NET 8) che cifra i vault e li monta come filesystem virtuale tramite Dokany. Nessun server, nessun account, nessun aggiornamento forzato.

### Filosofia

- **Nessun server.** Tutto avviene sul tuo PC. Non esiste un backend che possa raccogliere dati, chiavi o statistiche.
- **Nessun aggiornamento forzato.** Se una versione ti funziona, tienila. Se vuoi aggiornare, scarichi la versione più recente dalla pagina [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) e la installi tu, quando vuoi.
- **Nessun abbonamento.** Software libero con licenza MIT.
- **Vault portabile.** La cartella cifrata è autosufficiente: puoi metterla dove vuoi (disco, chiavetta, cartella sincronizzata su cloud) e sbloccarla da qualsiasi PC con LocalCrypt installato, usando la password o la chiave di recupero.

### Cosa fa

LocalCrypt protegge qualsiasi cartella locale (incluse quelle sincronizzate con servizi cloud) cifrando sia i contenuti sia i nomi e i percorsi dei file. Da sbloccata, la cartella si usa come un normale disco (`V:`–`Z:`), senza condivisioni di rete.

- **Filesystem virtuale al volo**: le letture/scritture passano dai callback Dokany; non viene creata una cache o una cartella temporanea con file in chiaro.
- **Formati compatibili**: i vault esistenti v1 e v2 restano leggibili e scrivibili; i file v1 sono decifrati in RAM per l'intera durata dell'handle. I nuovi vault v3 cifrano blocchi autenticati da 64 KiB e legano crittograficamente header e contenuti al percorso virtuale.
- **Migrazione controllata**: i vault v1/v2 mostrano un avviso e consentono di creare una copia v3 separata, preservando l'originale e senza scrivere file in chiaro su disco.
- **Crittografia**: AES-256-GCM per contenuti, percorsi relativi e master key; PBKDF2-SHA512 (600.000 iterazioni) con salt casuale per derivare le chiavi da password e chiave di recupero.
- **Nomi cifrati**: i percorsi interni sono cifrati e salvati come nomi opachi `.lc`/`.lcd`.
- **Windows Hello/TPM opzionale** per lo sblocco su questo dispositivo; password e chiave di recupero restano il metodo portabile.
- **Sblocco dalla Home**: fai doppio clic su un volume per aprire le opzioni password o Windows Hello; la scheda di recupero consente di cambiare password e genera una nuova chiave di recupero, invalidando quella precedente.
- **Vault spostati**: se la cartella registrata non è disponibile, la Home mostra lo stato e permette di ricollegare il vault senza perdere la lettera assegnata.
- **Prima creazione senza preparazione manuale**: per default LocalCrypt crea `Documenti\LocalCrypt\<Nome volume>` quando avvii la cifratura; puoi cambiare la cartella padre oppure scegliere esplicitamente di cifrare sul posto una cartella esistente.
- **Blocco automatico** dopo 60 secondi e richiesta di blocco differita fino alla fine delle operazioni I/O attive.
- **Chiave di recupero** per sbloccare il vault o reimpostare la password.
- **Gestione della chiave**: buffer nativo bloccato in RAM, protetto con `CryptProtectMemory` e azzerato dopo l'uso o lo smontaggio.

L'installer include il setup ufficiale Dokany x64 (v2.3.1.1000), verificato in CI con SHA-256. La casella **Installa il driver Dokany** è facoltativa e non selezionata per default; se la scegli, il setup Dokany mostra la propria procedura e Windows richiede l'approvazione UAC per installare il driver. Se rifiuti o annulli e Dokany non è già installato, LocalCrypt viene installato ma alla successiva apertura mostra un avviso e si chiude. Puoi installare Dokany in seguito dal progetto [dokan-dev/dokany](https://github.com/dokan-dev/dokany), quindi riaprire LocalCrypt.

### Download e installazione

1. Vai alla pagina [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases).
2. Scarica l'installer della versione che preferisci.
3. *(Consigliato)* Verifica l'hash SHA-256 del file con quello indicato nella release:
   ```powershell
   Get-FileHash .\LocalCrypt-Setup-1.0.0.exe -Algorithm SHA256
   ```
4. Esegui l'installer.

### Compilare dai sorgenti

Requisiti: Windows, [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) e il driver Dokany per montare i volumi.

```
dotnet build -c Release
dotnet run
dotnet test tests\LocalCrypt.Tests\LocalCrypt.Tests.csproj
```

### Modello di minaccia

**Da cosa protegge**

- Furto o smarrimento del disco, della chiavetta o del PC spento.
- Accesso di terzi alla cartella sincronizzata su un servizio cloud: chi la copia vede solo blob e nomi cifrati.

**Da cosa NON protegge**

- **Malware o persone con accesso al PC mentre il vault è montato.** Con il vault sbloccato i file sono accessibili in chiaro.
- **Keylogger** che catturano la password mentre la digiti.
- **Contenuto in chiaro mentre il vault è montato.** I dati necessari alle operazioni sono presenti in RAM; i file v1 legacy sono mantenuti interamente in RAM per handle, mentre il formato v2 decifra solo i blocchi richiesti.
- **Sostituzione/rollback dei file nei vault legacy v1/v2.** Questi formati non legano il contenuto autenticato al percorso; un attaccante che può modificare il vault può sostituire o ripristinare file cifrati validi. I nuovi vault v3 rifiutano la sostituzione tra percorsi. La migrazione dei vault legacy non è automatica.
- **Replay sullo stesso percorso nei vault v3.** Il binding rileva lo spostamento di un blob su un percorso diverso, ma non rileva il ripristino di una versione cifrata precedente dello stesso file né la cancellazione di entry.
- **Pagefile, ibernazione e crash dump di Windows.** L'app non può garantire che Windows non copi pagine di memoria o buffer del kernel su disco.
- **Spegnimento entro un tempo rigido.** L'app arresta timer, smonta e azzera le chiavi senza dialoghi; Dokany e Windows non offrono una garanzia deterministica di completamento entro 500 ms.
- **Interruzioni durante la cifratura iniziale.** Quando si cifra una cartella esistente, gli originali restano in chiaro sul posto fino al completamento della cifratura e alla loro rimozione; fai un backup prima di iniziare.
- **Vecchie versioni dell'app sui vault v2/v3.** I vault v1/v2 esistenti restano compatibili con questa versione, ma le versioni precedenti di LocalCrypt non possono leggere i nuovi vault v2/v3.
- **Attacchi alla password.** Chi possiede la cartella del vault può provare a indovinare la password offline. PBKDF2 rallenta l'attacco ma non lo impedisce: usa una passphrase lunga e unica.

LocalCrypt non è stato sottoposto a un audit di sicurezza indipendente. Per dati critici valuta anche strumenti già verificati dalla comunità.

### Avvertenze d'uso

- **Se perdi sia la password sia la chiave di recupero, i dati non sono recuperabili.** Non esiste nessuno che possa resettarli per te.
- **Usa il vault da un solo PC alla volta**, soprattutto se la cartella è sincronizzata su cloud: modifiche simultanee possono generare conflitti.
- **Fai un backup** della cartella cifrata e conserva la chiave di recupero in un luogo separato.

---

<a id="english"></a>
## English

LocalCrypt is a Windows system tray app (.NET 8) that encrypts vaults and mounts them as a Dokany virtual filesystem. No server, no account, no forced updates.

### Philosophy

- **No server.** Everything happens on your PC. There is no backend that could collect data, keys or statistics.
- **No forced updates.** If a version works for you, keep it. If you want to upgrade, download the latest version from the [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) page and install it whenever you like.
- **No subscription.** Free software under the MIT license.
- **Portable vault.** The encrypted folder is self-contained: put it anywhere (disk, USB stick, cloud-synced folder) and unlock it from any PC with LocalCrypt installed, using your password or recovery key.

### What it does

LocalCrypt protects any local folder (including folders synced with cloud services) by encrypting both file contents and file names/paths. Once unlocked, the folder works like a regular drive (`V:`–`Z:`), with no network shares involved.

- **On-the-fly virtual filesystem**: reads and writes go through Dokan callbacks; the app does not create a plaintext mount cache or plaintext temporary files.
- **Compatible formats**: existing v1 and v2 vaults remain readable and writable; v1 files are decrypted in memory for the lifetime of their handles. New v3 vaults use authenticated 64 KiB chunks and cryptographically bind the header and contents to the virtual path.
- **Controlled migration**: v1/v2 vaults show an integrity warning and offer creation of a separate v3 copy, leaving the original untouched and never writing plaintext files to disk.
- **Cryptography**: AES-256-GCM for contents, relative paths and the master key; PBKDF2-SHA512 (600,000 iterations) with a random salt to derive keys from password and recovery key.
- **Encrypted names**: internal paths are encrypted and stored as opaque `.lc`/`.lcd` names.
- **Optional Windows Hello/TPM** for device-local unlock; password and recovery key remain the portable fallback.
- **Unlock from Home**: double-click a volume to choose password or Windows Hello; the recovery tab changes the password and creates a new recovery key, invalidating the previous one.
- **Moved vaults**: if a registered folder is unavailable, Home shows its status and lets you relink the vault without losing its assigned drive letter.
- **No manual folder setup**: by default, LocalCrypt creates `Documents\LocalCrypt\<Volume name>` when encryption starts; you can choose another parent folder or explicitly encrypt an existing folder in place.
- **Auto-lock** after 60 seconds, deferred until active I/O callbacks finish.
- **Recovery key** to unlock the vault or reset the password.
- **Key handling**: native locked RAM buffer protected with `CryptProtectMemory` and zeroed after use or unmount.

The installer bundles the official Dokany x64 setup (v2.3.1.1000), SHA-256-verified in CI. The **Install Dokany driver** option is optional and unchecked by default; selecting it launches Dokany's own setup, and Windows requests UAC approval to install the driver. If you decline or cancel and Dokany is not already installed, LocalCrypt is installed but displays a warning and exits when opened. You can install Dokany later from [dokan-dev/dokany](https://github.com/dokan-dev/dokany), then relaunch LocalCrypt.

### Download and install

1. Go to the [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) page.
2. Download the installer for the version you prefer.
3. *(Recommended)* Verify the file's SHA-256 hash against the one listed in the release:
   ```powershell
   Get-FileHash .\LocalCrypt-Setup-1.0.0.exe -Algorithm SHA256
   ```
4. Run the installer.

### Build from source

Requirements: Windows, the [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), and the Dokany driver to mount volumes.

```
dotnet build -c Release
dotnet run
dotnet test tests\LocalCrypt.Tests\LocalCrypt.Tests.csproj
```

### Threat model

**What it protects against**

- Theft or loss of a disk, USB stick or powered-off PC.
- Third-party access to a folder synced to a cloud service: whoever copies it sees only encrypted blobs and names.

**What it does NOT protect against**

- **Malware or people with access to your PC while the vault is mounted.** With the vault unlocked, files are accessible in plaintext.
- **Keyloggers** that capture your password as you type it.
- **Plaintext in RAM while mounted.** Data required for operations is present in memory; legacy v1 files are buffered in memory for each handle, while v2/v3 decrypt only requested chunks.
- **Legacy v1/v2 file substitution or rollback.** Those formats do not bind authenticated content to its path; an attacker able to modify the vault can substitute or replay valid encrypted files. New v3 vaults reject cross-path substitution. Legacy vaults are not migrated automatically.
- **Same-path replay in v3 vaults.** Path binding detects moving a blob to a different virtual path, but does not detect replaying an older valid version of the same file or deleting entries.
- **Windows paging, hibernation, or crash dumps.** The app cannot guarantee Windows will not write process pages or kernel buffers to disk.
- **A strict shutdown time bound.** The app stops timers, unmounts and clears keys without dialogs, but Dokan and Windows cannot guarantee completion within 500 ms.
- **Interrupted initial encryption.** When encrypting an existing folder, original files remain in place until encryption finishes and they are removed; make a backup before starting.
- **Older app versions with v2/v3 vaults.** Existing v1/v2 vaults remain compatible, but older LocalCrypt versions cannot read new v2/v3 vaults.
- **Password attacks.** Anyone holding the vault folder can try to guess the password offline. PBKDF2 slows an attack down but does not prevent it: use a long, unique passphrase.

LocalCrypt has not undergone an independent security audit. For critical data, consider also community-vetted tools.

### Usage warnings

- **If you lose both your password and your recovery key, your data is unrecoverable.** There is nobody who can reset them for you.
- **Use the vault from one PC at a time**, especially if the folder is cloud-synced: simultaneous edits can cause conflicts.
- **Back up** the encrypted folder and store the recovery key in a separate place.

---

## Licenza / License

Distribuito sotto licenza MIT. / Distributed under the MIT license. Vedi / See [LICENSE](LICENSE).
