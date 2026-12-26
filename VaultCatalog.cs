using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LocalCrypt;

public sealed class VaultCatalog
{
    private readonly string _catalogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CiaoDev",
        "LocalCrypt",
        "vaults.json");

    private readonly List<VaultCatalogEntry> _entries;

    public IReadOnlyList<VaultCatalogEntry> Entries => _entries;

    public string? LoadError { get; }

    public VaultCatalog()
    {
        if (!File.Exists(_catalogPath))
        {
            _entries = new List<VaultCatalogEntry>();
            return;
        }

        try
        {
            var json = File.ReadAllText(_catalogPath);
            var loaded = JsonSerializer.Deserialize<List<VaultCatalogEntry?>>(json)
                ?? throw new InvalidDataException("Il catalogo dei vault non contiene una lista valida.");

            _entries = new List<VaultCatalogEntry>();
            foreach (var entry in loaded)
            {
                if (entry is null
                    || string.IsNullOrWhiteSpace(entry.FolderPath)
                    || string.IsNullOrWhiteSpace(entry.DriveLetter))
                    continue;

                try
                {
                    entry.FolderPath = Path.GetFullPath(entry.FolderPath);
                }
                catch (Exception)
                {
                    continue;
                }

                _entries.Add(entry);
            }
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or JsonException
                                   or InvalidDataException
                                   or NotSupportedException
                                   or ArgumentException)
        {
            _entries = new List<VaultCatalogEntry>();
            TryKeepCorruptCopy();
            LoadError =
                $"Il catalogo dei volumi non è leggibile ({ex.Message}).\n\n" +
                "LocalCrypt parte con la Home vuota. I vault non vengono toccati: " +
                "puoi aggiungerli di nuovo con «Aggiungi vault esistente...». " +
                "Il file originale è stato copiato accanto a sé stesso con un nome che inizia con vaults.json.corrupt-.";
        }
    }

    private void TryKeepCorruptCopy()
    {
        try
        {
            if (!File.Exists(_catalogPath))
                return;
            var backupPath = _catalogPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(_catalogPath, backupPath, overwrite: true);
        }
        catch
        {
            // Se la copia non riesce, il catalogo originale resta comunque al suo posto.
        }
    }

    public void AddOrUpdate(string folderPath, string driveLetter)
    {
        var fullPath = Path.GetFullPath(folderPath);
        var existing = _entries.FirstOrDefault(entry =>
            string.Equals(entry.FolderPath, fullPath, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
            _entries.Add(new VaultCatalogEntry(fullPath, driveLetter));
        else
            existing.DriveLetter = driveLetter;

        Save();
    }

    public void Relink(VaultCatalogEntry entry, string folderPath)
    {
        var fullPath = Path.GetFullPath(folderPath);
        var duplicate = _entries.FirstOrDefault(candidate =>
            !ReferenceEquals(candidate, entry)
            && string.Equals(candidate.FolderPath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
            throw new InvalidOperationException("Questo vault è già presente nella Home.");

        if (!_entries.Contains(entry))
            throw new InvalidOperationException("Il volume non è più registrato nel catalogo.");

        entry.FolderPath = fullPath;
        Save();
    }

    public void Remove(VaultCatalogEntry entry)
    {
        var index = _entries.IndexOf(entry);
        if (index < 0)
            throw new InvalidOperationException("Il volume non è più registrato nel catalogo.");

        _entries.RemoveAt(index);
        try
        {
            Save();
        }
        catch
        {
            _entries.Insert(index, entry);
            throw;
        }
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_catalogPath)
            ?? throw new InvalidOperationException("Percorso del catalogo non valido.");
        Directory.CreateDirectory(directory);

        var temporaryPath = _catalogPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_entries, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
        File.Move(temporaryPath, _catalogPath, overwrite: true);
    }
}

public sealed class VaultCatalogEntry
{
    public string FolderPath { get; set; }
    public string DriveLetter { get; set; }

    public VaultCatalogEntry(string folderPath, string driveLetter)
    {
        FolderPath = folderPath;
        DriveLetter = driveLetter;
    }
}
