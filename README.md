# LocalCrypt

[Italiano](#italiano) | [English](#english)

---

<a id="italiano"></a>
## Italiano

**LocalCrypt cifra le tue cartelle e le trasforma in un disco virtuale che si apre solo quando lo sblocchi tu.** È un'app per Windows che vive nell'area di notifica (.NET 8) e usa Dokany per montare i vault.

<p align="center"><img src="docs/screenshots/vault-sbloccato.png" alt="LocalCrypt con un vault sbloccato come unità X: e, sotto, la cartella cifrata sul disco" width="860"></p>
<p align="center"><em>A sinistra l'app con un vault sbloccato. In alto a destra il disco virtuale X: come lo vedi tu, in basso la cartella cifrata com'è davvero sul disco. </em></p>

### Come la pensiamo

- **Nessun server.** Tutto viene elaborato sul tuo PC. Non c'è nessun backend che possa raccogliere dati, chiavi o statistiche, perché semplicemente non esiste.
- **Gli aggiornamenti li decidi tu.** Se una versione ti funziona, tienila. Se vuoi aggiornare, scarichi l'ultima dalla pagina [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) e la installi quando ti va.
- **Nessun abbonamento.** LocalCrypt è distribuito con licenza PolyForm Noncommercial 1.0.0, per usi non commerciali.
- **Il vault viaggia con te.** La cartella cifrata è autosufficiente: mettila dove vuoi (disco, chiavetta, cartella sincronizzata sul cloud) e sbloccala da qualsiasi PC con LocalCrypt, con la password o con la chiave di recupero.

### Requisiti minimi

- Windows 10 (versione 2004, build 19041) o più recente, a 64 bit.
- Il driver [Dokany](https://github.com/dokan-dev/dokany) per montare i volumi. Puoi installarlo insieme a LocalCrypt (vedi sotto).

### Cosa fa, in pratica

Proteggi una cartella locale oppure sincronizzata con un servizio cloud e LocalCrypt cifra sia i contenuti sia i nomi e i percorsi dei file. Quando la sblocchi, la ritrovi come un normale disco (lettere da `A:` a `Z:`, se disponibili)

<p align="center"><img src="docs/screenshots/nuovo-volume.png" alt="Scheda Nuovo volume" width="520"></p>

- **Disco virtuale.** Letture e scritture passano da Dokany: non viene creata nessuna cache né cartella temporanea con file in chiaro.
- **Crittografia.** AES-256-GCM per contenuti, percorsi e master key. Le chiavi si ricavano da password e chiave di recupero con PBKDF2-SHA512 (600.000 iterazioni) e un salt casuale.
- **Nomi illeggibili.** I percorsi interni sono cifrati e salvati come nomi opachi `.lc` / `.lcd`.
- **Windows Hello / TPM.** Per sbloccare comodamente le cartelle dal tuo pc. Password e chiave di recupero restano il modo portatile.
- **Sblocco dalla Home.** Doppio clic su un volume e scegli password o Windows Hello. Dalla scheda di recupero puoi cambiare password: ti viene data una nuova chiave di recupero e la vecchia smette di funzionare.
- **Vault spostato?** Se la cartella non si trova più, la Home te lo dice e ti lascia ricollegarla senza perdere la lettera di unità assegnata.
- **Rimozione dalla Home.** Rimuove un vault bloccato dall'elenco e libera la lettera assegnata, senza cancellare i file cifrati.
- **Primo vault senza preparativi.** Per default LocalCrypt crea `Documenti\LocalCrypt\<Nome volume>`. Puoi scegliere un'altra cartella padre oppure cifrare sul posto una cartella che hai già.
- **Chiave di recupero.** Te la mostra alla creazione, con i pulsanti Copia e Salva. Sono 48 caratteri esadecimali a gruppi di 6 (24 byte casuali). Serve per sbloccare il vault o reimpostare la password: conservala altrove.
- **Password.** Minimo 6 caratteri.
- **Chiavi trattate con cura.** Vivono in un buffer nativo bloccato in RAM, protetto con `CryptProtectMemory` e azzerato dopo l'uso o allo smontaggio.

<p align="center"><img src="docs/screenshots/home-vault-spostato.png" alt="Home di LocalCrypt con due vault spostati e il pulsante Individua vault" width="520"></p>
<p align="center"><em>La Home. Se una cartella non si trova più, "Individua vault…" la ricollega senza perdere la lettera di unità.</em></p>

#### Vault di versioni precedenti

I vault v1 e v2 continuano a funzionare in lettura e scrittura. I nuovi vault (v3) usano blocchi autenticati da 64 KiB e legano contenuti e intestazioni al percorso del file. I vecchi vault mostrano un avviso e ti permettono di creare una copia v3 a parte: l'originale non viene toccato e nessun file finisce in chiaro su disco. La migrazione non è automatica.

### Nella vita di tutti i giorni

<!-- SCREENSHOT: icona nella tray con il menu aperto -->

- **Sta nella tray.** Se chiudi la finestra con la X, LocalCrypt si nasconde nell'area di notifica e i volumi restano montati. Dal menu dell'icona puoi scegliere *Apri*, *Blocca tutti i volumi* o *Esci* (smonta tutto e chiude l'app).
- **Una sola finestra.** Se riavvii LocalCrypt mentre è già in esecuzione, ti riporta davanti quella aperta.
- **Da riga di comando.** `LocalCrypt.exe --lock` blocca tutti i volumi dell'istanza in esecuzione (se l'app non è aperta, non fa nulla).
- **Blocca disco dal volume.** Nella cartella principale del volume trovi il collegamento *!Blocca Disco* con l'icona di LocalCrypt: un doppio clic blocca i volumi (come `--lock`).
- **Si blocca da solo.** Un volume si smonta dopo 60 secondi di inattività. Le operazioni I/O rinnovano il timer, senza interrompere un upload in corso. Si blocca subito anche quando blocchi Windows (Win+L) o spegni/esci dalla sessione.

### Scarica e installa

L'installer non chiede i permessi di amministratore: installa per il tuo utente. L'unica eccezione è il driver Dokany, facoltativo, per cui Windows chiede conferma (UAC).

1. Vai alla pagina [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) oppure (https://home.ciaodev.cc.cd/dettaglio?app=LocalCrypt)
2. Scarica l'installer della versione che preferisci.
3. *(Consigliato)* Controlla che l'hash SHA-256 coincida con quello scritto nella release:
   ```powershell
   Get-FileHash .\LocalCrypt-Setup-1.0.0.exe -Algorithm SHA256
   ```
4. Avvia l'installer.

L'installer include il setup ufficiale di Dokany x64 (v2.3.1.1000), verificato in CI con SHA-256. La casella **Installa il driver Dokany** è facoltativa e non è selezionata di default: se la spunti, parte il setup di Dokany e Windows ti chiede il consenso. Se rifiuti e Dokany non è già installato, LocalCrypt si installa comunque ma, all'apertura, ti avvisa e si chiude. Puoi installare Dokany in un secondo momento dal progetto [dokan-dev/dokany](https://github.com/dokan-dev/dokany) e riaprire LocalCrypt.

### Compilare dai sorgenti

Ti servono Windows, l'[SDK .NET 8.0](https://dotnet.microsoft.com/download/dotnet/8.0) e il driver Dokany per montare i volumi.

```
dotnet build -c Release
dotnet run
dotnet test tests\LocalCrypt.Tests\LocalCrypt.Tests.csproj
```

### Sicurezza: cosa aspettarsi (e cosa no)

Meglio saperlo prima. Questo è il modello di minaccia.

**Da cosa ti protegge**

- Furto o smarrimento di disco, chiavetta o PC spento.
- Chi mette le mani sulla cartella sincronizzata sul cloud: copiandola vede solo blob e nomi cifrati.

**Da cosa NON ti protegge**

- **Malware o persone sul tuo PC mentre il vault è montato.** A vault sbloccato i file sono leggibili in chiaro.
- **Keylogger** che catturano la password mentre la digiti.
- **Il contenuto in RAM mentre è montato.** I dati che servono alle operazioni sono in memoria. I file dei vault v1 vengono tenuti interi in RAM per ogni handle; v2 e v3 decifrano solo i blocchi richiesti.
- **I metadati.** Nomi e percorsi sono cifrati, ma il file `.localcrypt` contiene in chiaro il nome del volume e la versione del formato, e chi ha la cartella può vedere quanti blob ci sono e quanto sono grandi.
- **Sostituzione o rollback nei vault v1/v2.** Questi formati non legano il contenuto al percorso: chi può modificare il vault potrebbe sostituire o ripristinare file cifrati validi. I vault v3 rifiutano la sostituzione tra percorsi.
- **Replay sullo stesso percorso nei vault v3.** Un blob spostato altrove viene scoperto, ma non il ripristino di una versione precedente dello stesso file né la cancellazione di elementi.
- **Pagefile, ibernazione e crash dump di Windows.** L'app non può impedire a Windows di scrivere su disco pagine di memoria o buffer del kernel.
- **Uno spegnimento entro un tempo rigido.** L'app ferma i timer, smonta e azzera le chiavi senza dialoghi, ma Dokany e Windows non garantiscono di finire entro 500 ms.
- **Interruzioni durante la prima cifratura, e le tracce degli originali.** Quando cifri una cartella esistente, gli originali restano in chiaro dove sono finché la cifratura non termina e vengono rimossi. Vengono poi eliminati normalmente, non sovrascritti: sul disco possono restare tracce recuperabili. Fai un backup prima di cominciare.
- **Vecchie versioni di LocalCrypt sui nuovi vault.** Le versioni precedenti non riescono a leggere i vault v2/v3.
- **Attacchi alla password.** Chi ha la cartella del vault può provare a indovinare la password offline. PBKDF2 rallenta l'attacco, ma non lo ferma: più la passphrase è lunga e unica, meglio è.

LocalCrypt non è mai stato sottoposto a un audit di sicurezza indipendente. Per dati davvero critici, valuta anche strumenti già passati al vaglio della community.

### Prima di cominciare

- **Se perdi sia la password sia la chiave di recupero, i dati sono persi.** Non c'è nessuno che possa resettarle per te.
- **Usa il vault da un solo PC alla volta**, soprattutto se la cartella è sul cloud: modifiche simultanee possono creare conflitti.
- **Fai un backup** della cartella cifrata e tieni la chiave di recupero in un posto separato.

---

<a id="english"></a>
## English

**LocalCrypt encrypts your folders and turns them into a virtual drive that only opens when you unlock it.** It's a Windows system tray app (.NET 8) that uses Dokany to mount vaults. No server, no account, no updates pushed on you.

<p align="center"><img src="docs/screenshots/vault-sbloccato.png" alt="LocalCrypt with an unlocked vault mounted as drive X: and, below, the encrypted folder on disk" width="860"></p>
<p align="center"><em>On the left, the app with an unlocked vault. Top right, the virtual drive X: as you see it; bottom, the encrypted folder as it really is on disk: just blobs and unreadable names.</em></p>

### How we think about it

- **No server.** Everything happens on your PC. There's no backend that could collect data, keys or statistics, because there simply isn't one.
- **Updates are your call.** If a version works for you, keep it. If you want to upgrade, grab the latest from the [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) page and install it whenever you like.
- **No subscription.** LocalCrypt is distributed under the PolyForm Noncommercial 1.0.0 license, for noncommercial purposes.
- **Your vault travels with you.** The encrypted folder is self-contained: put it anywhere (disk, USB stick, cloud-synced folder) and unlock it from any PC with LocalCrypt, using your password or recovery key.

### What you need

- Windows 10 (version 2004, build 19041) or later, 64-bit.
- The [Dokany](https://github.com/dokan-dev/dokany) driver to mount volumes. You can install it together with LocalCrypt (see below).

### What it does, in practice

You protect a local folder (including one synced with a cloud service) and LocalCrypt encrypts both file contents and file names/paths. Once unlocked, it shows up as a regular drive (letters `A:` to `Z:`, when available), with no network shares involved.

<p align="center"><img src="docs/screenshots/nuovo-volume.png" alt="New volume tab" width="520"></p>

- **On-the-fly virtual drive.** Reads and writes go through Dokany: no plaintext cache or temporary folder is created.
- **Cryptography.** AES-256-GCM for contents, paths and the master key. Keys are derived from your password and recovery key with PBKDF2-SHA512 (600,000 iterations) and a random salt.
- **Unreadable names.** Internal paths are encrypted and stored as opaque `.lc` / `.lcd` names.
- **Windows Hello / TPM, if you want it.** For convenient unlock on this PC. Password and recovery key remain the portable way in.
- **Unlock from Home.** Double-click a volume and choose password or Windows Hello. From the recovery tab you can change your password: you get a new recovery key and the old one stops working.
- **Moved your vault?** If the folder can't be found, Home tells you and lets you relink it without losing its assigned drive letter.
- **Remove from Home.** Remove a locked vault from the list and free its assigned drive letter without deleting encrypted files.
- **First vault, no prep.** By default LocalCrypt creates `Documents\LocalCrypt\<Volume name>`. You can pick another parent folder, or encrypt an existing folder in place.
- **Recovery key.** Shown when you create the vault, with Copy and Save buttons. It's 48 hexadecimal characters in groups of 6 (24 random bytes). It unlocks the vault or resets the password: keep it somewhere else.
- **Password.** Minimum 6 characters, but if what's inside matters to you, pick a long passphrase that's yours alone.
- **Keys handled with care.** They live in a native locked RAM buffer, protected with `CryptProtectMemory` and zeroed after use or on unmount.

<p align="center"><img src="docs/screenshots/home-vault-spostato.png" alt="LocalCrypt Home with two moved vaults and the relink button" width="520"></p>
<p align="center"><em>The Home screen. If a folder can't be found anymore, "Individua vault…" relinks it without losing the drive letter.</em></p>

#### Vaults from earlier versions

v1 and v2 vaults keep working for reading and writing. New (v3) vaults use authenticated 64 KiB chunks and bind contents and headers to the file's path. Older vaults show a warning and let you create a separate v3 copy: the original is left untouched and no plaintext file ever lands on disk. Migration is not automatic.

### Day to day

<!-- SCREENSHOT: tray icon with its menu open -->

- **It lives in the tray.** If you close the window with the X, LocalCrypt hides in the notification area and your volumes stay mounted. The tray menu offers *Open*, *Lock all volumes* and *Exit* (unmounts everything and quits).
- **One window only.** Launching LocalCrypt while it's already running brings the open window to the front.
- **From the command line.** `LocalCrypt.exe --lock` locks all volumes of the running instance (if the app isn't running, it does nothing).
- **Lock from the volume.** In the root of the volume there is the *!Blocca Disco* shortcut with the LocalCrypt icon: double-click to lock the volumes (same as `--lock`).
- **It locks itself.** A volume unmounts after 60 seconds of inactivity. I/O operations renew the timer without interrupting an upload in progress. It also locks right away when you lock Windows (Win+L) or shut down / sign out.

### Download and install

The installer doesn't ask for administrator rights: it installs for your user. The one exception is the optional Dokany driver, for which Windows asks for confirmation (UAC).

1. Go to the [Releases](https://github.com/pigozzothomas884-cmyk/LocalCrypt/releases) page.
2. Download the installer for the version you prefer.
3. *(Recommended)* Check that the SHA-256 hash matches the one in the release:
   ```powershell
   Get-FileHash .\LocalCrypt-Setup-1.0.0.exe -Algorithm SHA256
   ```
4. Run the installer.

The installer bundles the official Dokany x64 setup (v2.3.1.1000), SHA-256-verified in CI. The **Install Dokany driver** option is optional and unchecked by default: if you tick it, Dokany's own setup starts and Windows asks for your consent. If you decline and Dokany isn't already installed, LocalCrypt still installs but warns you and exits when opened. You can install Dokany later from [dokan-dev/dokany](https://github.com/dokan-dev/dokany) and relaunch LocalCrypt.

### Build from source

You need Windows, the [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and the Dokany driver to mount volumes.

```
dotnet build -c Release
dotnet run
dotnet test tests\LocalCrypt.Tests\LocalCrypt.Tests.csproj
```

### Security: what to expect (and what not)

Better to know up front. This is the threat model.

**What it protects you from**

- Theft or loss of a disk, USB stick or powered-off PC.
- Anyone getting hold of the cloud-synced folder: copying it only gets them encrypted blobs and names.

**What it does NOT protect you from**

- **Malware or people on your PC while the vault is mounted.** With the vault unlocked, files are readable in plaintext.
- **Keyloggers** that capture your password as you type it.
- **Contents in RAM while mounted.** Data needed for operations sits in memory. v1 files are held whole in RAM for each handle; v2 and v3 decrypt only the chunks requested.
- **Metadata.** Names and paths are encrypted, but the `.localcrypt` file stores the volume name and format version in plaintext, and anyone with the folder can see how many blobs there are and how big they are.
- **Substitution or rollback in v1/v2 vaults.** These formats don't bind content to its path: someone who can modify the vault could swap in or restore valid encrypted files. v3 vaults reject cross-path substitution.
- **Same-path replay in v3 vaults.** A blob moved elsewhere is detected, but restoring an older version of the same file or deleting entries is not.
- **Windows paging, hibernation and crash dumps.** The app can't stop Windows from writing memory pages or kernel buffers to disk.
- **A strict shutdown time bound.** The app stops timers, unmounts and clears keys without dialogs, but Dokany and Windows don't guarantee completion within 500 ms.
- **Interrupted first-time encryption, and traces of the originals.** When you encrypt an existing folder, the originals stay in place in plaintext until encryption finishes and they're removed. They're then deleted normally, not overwritten: recoverable traces may remain on disk. Back up before you start.
- **Older LocalCrypt versions on new vaults.** Earlier versions can't read v2/v3 vaults.
- **Password attacks.** Anyone holding the vault folder can try to guess the password offline. PBKDF2 slows an attack down but doesn't stop it: the longer and more unique your passphrase, the better.

LocalCrypt has never undergone an independent security audit. For truly critical data, consider community-vetted tools as well.

### Before you start

- **If you lose both your password and your recovery key, your data is gone.** There's nobody who can reset them for you.
- **Use the vault from one PC at a time**, especially if the folder is in the cloud: simultaneous edits can cause conflicts.
- **Back up** the encrypted folder and keep the recovery key somewhere separate.

---

## Licenza / License

Distribuito sotto licenza PolyForm Noncommercial 1.0.0. / Distributed under the PolyForm Noncommercial 1.0.0 license. Vedi / See [LICENSE](LICENSE).
