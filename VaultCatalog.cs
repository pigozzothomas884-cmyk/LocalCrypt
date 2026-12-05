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

    public VaultCatalog()
    {
        if (!File.Exists(_catalogPath))
        {
            _entries = new List<VaultCatalogEntry>();
            return;
        }

        _entries = JsonSerializer.Deserialize<List<VaultCatalogEntry>>(File.ReadAllText(_catalogPath))
            ?? throw new InvalidDataException("Il catalogo dei vault non contiene una lista valida.");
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
