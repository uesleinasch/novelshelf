using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace NovelShelf.Core.Library;

public sealed partial class LibraryBackup(AppPaths paths)
{
    private const string DatabaseEntry = "library.db";
    private const string SettingsEntry = "settings.json";
    private const string CoversEntry = "covers";

    [GeneratedRegex(@"\A([0-9]+\.(jpg|src)|[0-9a-f]{32}\.jpg)\z")]
    private static partial Regex CoverName { get; }

    public void Export(string zipPath)
    {
        var temp = zipPath + ".tmp";
        var snapshot = Path.Combine(paths.Root, "backup.db.tmp");
        try
        {
            File.Delete(snapshot);
            new LibraryStore(paths.Database).SaveCopy(snapshot);
            using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(snapshot, DatabaseEntry);
                if (File.Exists(paths.Settings))
                    zip.CreateEntryFromFile(paths.Settings, SettingsEntry);
                if (Directory.Exists(paths.Covers))
                    foreach (var cover in Directory.EnumerateFiles(paths.Covers).Where(f => CoverName.IsMatch(Path.GetFileName(f))))
                        zip.CreateEntryFromFile(cover, $"{CoversEntry}/{Path.GetFileName(cover)}");
            }
            File.Move(temp, zipPath, overwrite: true);
        }
        catch (SqliteException e)
        {
            throw new InvalidOperationException($"Não foi possível copiar o banco da biblioteca: {e.Message}", e);
        }
        finally
        {
            File.Delete(snapshot);
            File.Delete(temp);
        }
    }

    public void PrepareRestore(string zipPath)
    {
        var temp = paths.PendingRestore + ".tmp";
        DeleteFolder(temp);
        try
        {
            Extract(zipPath, temp);
            LibraryStore.EnsureRestorable(Path.Combine(temp, DatabaseEntry));
            Export(Path.Combine(paths.Root, $"antes-da-restauracao-{DateTime.Now:yyyyMMdd-HHmmss}.zip"));
            DeleteFolder(paths.PendingRestore);
            Directory.Move(temp, paths.PendingRestore);
        }
        finally
        {
            DeleteFolder(temp);
        }
    }

    public void ApplyPendingRestore()
    {
        var pending = paths.PendingRestore;
        if (!Directory.Exists(pending))
            return;

        var covers = Path.Combine(pending, CoversEntry);
        if (Directory.Exists(covers))
        {
            DeleteFolder(paths.Covers);
            Directory.Move(covers, paths.Covers);
        }

        var settings = Path.Combine(pending, SettingsEntry);
        if (File.Exists(settings))
            File.Move(settings, paths.Settings, overwrite: true);

        var database = Path.Combine(pending, DatabaseEntry);
        if (File.Exists(database))
        {
            // Um WAL do banco antigo ao lado do novo seria reaplicado pelo SQLite e corromperia a biblioteca.
            File.Delete(paths.Database + "-wal");
            File.Delete(paths.Database + "-shm");
            File.Move(database, paths.Database, overwrite: true);
        }

        DeleteFolder(pending);
    }

    private static void Extract(string zipPath, string target)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            Directory.CreateDirectory(Path.Combine(target, CoversEntry));
            foreach (var entry in zip.Entries)
            {
                var isCover = entry.FullName == $"{CoversEntry}/{entry.Name}" && CoverName.IsMatch(entry.Name);
                if (isCover || entry.FullName is DatabaseEntry or SettingsEntry)
                    entry.ExtractToFile(Path.Combine(target, entry.FullName), overwrite: true);
            }
        }
        catch (InvalidDataException e)
        {
            throw new InvalidOperationException(LibraryStore.NotABackup, e);
        }
        if (!File.Exists(Path.Combine(target, DatabaseEntry)))
            throw new InvalidOperationException(LibraryStore.NotABackup);
    }

    private static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
