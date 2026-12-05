# LocalCrypt OTF filesystem implementation

## Status

- [x] Repository inventory and architecture review completed.
- [x] DokanNet dependency, Windows target, and driver runtime preflight.
- [x] Virtual filesystem callbacks and encrypted storage format.
- [x] Legacy vault compatibility.
- [x] Native protected key storage and temporary-buffer zeroing.
- [x] Windows Hello consent and TPM-backed key wrapping.
- [x] Active I/O accounting, pending lock, and 60-second auto-lock.
- [x] Shutdown/session-lock handling and event cleanup.
- [x] Flat Home and New Volume views with saved vault catalog.
- [x] Runtime/install documentation and threat-model update.
- [x] Focused tests and full `dotnet build` verification.
- [ ] Real volume mount and I/O validation with the Dokany driver installed.

## Architecture decisions

- Use DokanNet and require its separately installed Windows driver/runtime.
- Keep existing vaults readable and writable with their PBKDF2-SHA512 and whole-file AES-GCM format.
- New vaults use format v3: random-access 64 KiB AES-GCM chunks authenticate the virtual path in the header and every chunk. Renames re-encrypt chunks under the new path. Older app versions cannot read v2/v3 vaults.
- Existing v1/v2 vaults remain readable and writable but do not cryptographically bind file content to its path. They are explicitly warned at mount and are not migrated automatically.
- A card action creates a separate v3 copy from a v1/v2 vault after password/recovery-key unlock; the source is unchanged, and the migration path uses in-memory plaintext only.
- Use KeyCredentialManager for Windows Hello user confirmation and a separate non-exportable CNG/TPM wrapper for the master key. Password unlock remains the portable recovery path.
- Do not create a plaintext mount cache. New-format callbacks decrypt/re-encrypt only the touched chunks; legacy whole-file entries are buffered in RAM to preserve compatibility.
- Track activity inside filesystem callbacks. Windows-level paging, hibernation, and crash dumps remain outside the application's guarantee.
- During system shutdown, prioritize unmounting and key zeroing over syncing the full volume.
- Latest verification: `dotnet build LocalCrypt.csproj --no-restore` succeeded with 0 warnings; 8 tests passed, including path substitution, partial-read zeroing, both legacy migration formats, and new-vault format checks.
- A real Dokany mount has not been exercised on this machine; driver/runtime availability remains unverified.

## Working notes

- The filesystem uses encrypted pathnames compatible with legacy vaults; v1/v2 content keeps its original format, while v3 chunk headers and records include a SHA-256 digest of the normalized virtual path as AES-GCM associated data.
- Path binding prevents cross-path substitution in new v3 vaults; it does not prevent same-path rollback. Legacy v1/v2 vaults retain their prior substitution limitation until explicitly migrated.
- Windows pagefile, hibernation, kernel buffers, and crash dumps are outside the application's plaintext-at-rest guarantee. A hard 500 ms shutdown bound cannot be guaranteed by a user-mode driver.
- Continue updating this checklist as implementation and verification steps complete.
