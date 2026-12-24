using System.IO.Compression;
using Microsoft.Data.Sqlite;
using NovelShelf.Core.Books;
using NovelShelf.Core.Library;

namespace NovelShelf.Tests.Library;

public sealed class LibraryBackupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-backup-").FullName;
    private readonly AppPaths _old;
    private readonly AppPaths _new;
    private readonly string _zip;

    public LibraryBackupTests()
    {
        _old = Paths("antigo");
        _new = Paths("novo");
        _zip = Path.Combine(_dir, "backup.zip");
    }

    [Fact]
    public void Restoring_on_another_pc_keeps_kindle_identity_and_state()
    {
        var before = Fill(_old, "Obra");
        new LibraryStore(_old.Database).SetCleanupRules(before.Id, "aviso");
        before = new LibraryStore(_old.Database).GetNovel(before.Id)!;
        File.WriteAllText(Path.Combine(_old.Covers, $"{before.Id}.jpg"), "capa");
        File.WriteAllText(Path.Combine(_old.Covers, $"{before.Id}.jpg.tmp"), "lixo");
        File.WriteAllText(Path.Combine(_old.Books, "obra.azw3"), "livro");
        File.WriteAllText(_old.Settings, "{\"LibraryGrid\":true}");
        Fill(_new, "Outra");
        File.WriteAllText(Path.Combine(_new.Covers, "99.jpg"), "capa antiga");

        new LibraryBackup(_old).Export(_zip);
        Restore(_new);

        using (var zip = ZipFile.OpenRead(_zip))
            Assert.Equal(["covers/1.jpg", "library.db", "settings.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        var store = new LibraryStore(_new.Database);
        var after = Assert.Single(store.GetNovels());
        Assert.Equal(before.BookId, after.BookId);
        Assert.Equal(BookExporter.UniqueIdFor(before.BookId), BookExporter.UniqueIdFor(after.BookId));
        Assert.Equal(BookExporter.FileNameFor(before), BookExporter.FileNameFor(after));
        Assert.Equal((before.SentAt, before.SentChapterCount), (after.SentAt, after.SentChapterCount));
        Assert.Equal("<p>Obra</p>", Assert.Single(store.GetChapters(after.Id)).Html);
        Assert.Equal("aviso", store.GetCleanupRules(after.Id));
        Assert.Equal([$"{before.Id}.jpg"], Directory.GetFiles(_new.Covers).Select(Path.GetFileName));
        Assert.Equal("{\"LibraryGrid\":true}", File.ReadAllText(_new.Settings));
        Assert.False(Directory.Exists(_new.PendingRestore));
    }

    [Fact]
    public void Export_includes_changes_still_in_the_wal()
    {
        Fill(_old, "Obra");
        using var open = Connect(_old.Database);
        Run(open, "PRAGMA wal_autocheckpoint = 0; UPDATE novels SET title = 'Só no WAL'");
        Assert.True(new FileInfo(_old.Database + "-wal").Length > 0);

        new LibraryBackup(_old).Export(_zip);
        Restore(_new);

        Assert.Equal("Só no WAL", Assert.Single(new LibraryStore(_new.Database).GetNovels()).Title);
    }

    [Theory]
    [InlineData("texto", "não é um backup")]
    [InlineData("sem banco", "não é um backup")]
    [InlineData("sqlite alheio", "não é um backup")]
    [InlineData("truncado", "corrompido")]
    [InlineData("versão nova", "versão mais nova")]
    [InlineData("pasta adulterada", "corrompido")]
    [InlineData("nome adulterado", "corrompido")]
    [InlineData("identidade adulterada", "corrompido")]
    public void Invalid_backup_is_refused_and_the_library_stays(string kind, string message)
    {
        Fill(_new, "Atual");
        Fill(_old, "Obra");
        var db = Path.Combine(_dir, "x.db");
        if (kind == "sqlite alheio")
        {
            using var other = Connect(db);
            Run(other, "CREATE TABLE t (a)");
        }
        else
            new LibraryStore(_old.Database).SaveCopy(db);
        if (kind == "truncado")
            using (var file = File.OpenWrite(db))
                file.SetLength(file.Length / 2);
        var sql = kind switch
        {
            "versão nova" => $"PRAGMA user_version = {LibraryStore.SchemaVersion + 1}",
            "pasta adulterada" => """
                INSERT INTO comic_chapters (novel_id, chapter_key, title, number, source_order, page_count, folder, downloaded_at)
                VALUES (1, 'k', 't', 1, 1, 1, '../..', '2026-01-01T00:00:00+00:00')
                """,
            "nome adulterado" => "UPDATE novels SET slug = '../fora'",
            "identidade adulterada" => "UPDATE novels SET book_id = '../fora'",
            _ => null,
        };
        if (sql is not null)
        {
            using var edit = Connect(db);
            Run(edit, sql);
        }
        if (kind == "texto")
            File.WriteAllText(_zip, "isto não é zip");
        else
            using (var zip = ZipFile.Open(_zip, ZipArchiveMode.Create))
                zip.CreateEntryFromFile(db, kind == "sem banco" ? "outro.db" : "library.db");

        var error = Assert.Throws<InvalidOperationException>(() => new LibraryBackup(_new).PrepareRestore(_zip));

        Assert.Contains(message, error.Message);
        Assert.False(Directory.Exists(_new.PendingRestore));
        Assert.False(Directory.Exists(_new.PendingRestore + ".tmp"));
        Assert.Equal("Atual", Assert.Single(new LibraryStore(_new.Database).GetNovels()).Title);
    }

    [Fact]
    public void Entries_outside_the_expected_names_are_ignored()
    {
        Fill(_old, "Obra");
        new LibraryBackup(_old).Export(_zip);
        using (var zip = ZipFile.Open(_zip, ZipArchiveMode.Update))
            foreach (var name in new[] { "../fora.txt", "covers/../../fora.jpg", "covers/a.jpg", "books/x.azw3" })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.WriteByte(1);
            }

        Restore(_new);

        Assert.Empty(Directory.GetFiles(_dir, "*fora*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_new.Covers));
        Assert.Empty(Directory.GetFiles(_new.Books));
    }

    [Fact]
    public void Backup_from_an_older_schema_is_migrated()
    {
        var db = Path.Combine(_dir, "v0.db");
        using (var old = Connect(db))
            Run(old, """
                CREATE TABLE novels (id INTEGER PRIMARY KEY, source_id TEXT NOT NULL, slug TEXT NOT NULL, url TEXT NOT NULL,
                    title TEXT NOT NULL, author TEXT, synopsis TEXT, cover_url TEXT, status TEXT, genres TEXT NOT NULL DEFAULT '',
                    remote_chapter_count INTEGER, first_chapter_url TEXT, book_id TEXT NOT NULL,
                    sent_chapter_count INTEGER NOT NULL DEFAULT 0, added_at TEXT NOT NULL, updated_at TEXT NOT NULL, sent_at TEXT,
                    UNIQUE (source_id, slug));
                INSERT INTO novels (source_id, slug, url, title, book_id, added_at, updated_at)
                VALUES ('novelmania', 'antiga', 'https://exemplo.com/antiga', 'Antiga', 'abc', '2026-11-18T00:00:00+00:00', '2026-11-18T00:00:00+00:00');
                """);
        using (var zip = ZipFile.Open(_zip, ZipArchiveMode.Create))
            zip.CreateEntryFromFile(db, "library.db");

        Restore(_new);

        Assert.Equal("abc", Assert.Single(new LibraryStore(_new.Database).GetNovels()).BookId);
    }

    [Fact]
    public void Backup_from_schema_8_gets_the_new_columns()
    {
        Fill(_old, "Obra");
        using (var db = Connect(_old.Database))
            Run(db, "ALTER TABLE novels DROP COLUMN language; ALTER TABLE novels DROP COLUMN cleanup_rules; ALTER TABLE novels DROP COLUMN own_title; ALTER TABLE novels DROP COLUMN own_author; PRAGMA user_version = 8;");
        var copy = Path.Combine(_dir, "v8.db");
        File.Copy(_old.Database, copy);
        using (var zip = ZipFile.Open(_zip, ZipArchiveMode.Create))
            zip.CreateEntryFromFile(copy, "library.db");

        Restore(_new);

        Assert.All(new LibraryStore(_new.Database).GetNovels(), n => Assert.Null(n.Language));
        Assert.Null(new LibraryStore(_new.Database).GetCleanupRules(1));
        using var restored = Connect(_new.Database);
        using var cmd = restored.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        Assert.Equal((long)LibraryStore.SchemaVersion, cmd.ExecuteScalar());
    }

    [Fact]
    public void Applying_drops_the_old_wal_and_resumes_after_an_interruption()
    {
        Fill(_old, "Obra");
        new LibraryBackup(_old).Export(_zip);
        var backup = new LibraryBackup(_new);
        backup.PrepareRestore(_zip);
        Directory.Delete(_new.Covers, recursive: true);
        Directory.Move(Path.Combine(_new.PendingRestore, "covers"), _new.Covers);
        File.WriteAllText(Path.Combine(_new.Covers, "1.jpg"), "já movida");
        File.WriteAllText(_new.Database + "-wal", "wal antigo");

        backup.ApplyPendingRestore();
        backup.ApplyPendingRestore();

        Assert.False(File.Exists(_new.Database + "-wal"));
        Assert.True(File.Exists(Path.Combine(_new.Covers, "1.jpg")));
        Assert.Equal("Obra", Assert.Single(new LibraryStore(_new.Database).GetNovels()).Title);
    }

    [Fact]
    public void The_safety_copy_brings_the_previous_library_back()
    {
        Fill(_new, "Atual");
        Fill(_old, "Obra");
        new LibraryBackup(_old).Export(_zip);
        Restore(_new);

        var safety = Assert.Single(Directory.GetFiles(_new.Root, "antes-da-restauracao-*.zip"));
        var target = Paths("terceiro");
        Restore(target, safety);

        Assert.Equal("Atual", Assert.Single(new LibraryStore(target.Database).GetNovels()).Title);
    }

    [Fact]
    public void Schema_version_matches_a_new_database()
    {
        _ = new LibraryStore(_new.Database);
        using var db = Connect(_new.Database);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";

        Assert.Equal((long)LibraryStore.SchemaVersion, cmd.ExecuteScalar());
    }

    private AppPaths Paths(string name)
    {
        var paths = new AppPaths(Path.Combine(_dir, name));
        paths.EnsureCreated();
        return paths;
    }

    private void Restore(AppPaths paths, string? zip = null)
    {
        var backup = new LibraryBackup(paths);
        backup.PrepareRestore(zip ?? _zip);
        backup.ApplyPendingRestore();
    }

    private static LibraryNovel Fill(AppPaths paths, string title)
    {
        var store = new LibraryStore(paths.Database);
        using (var db = Connect(paths.Database))
            Run(db, $"""
                INSERT INTO novels (source_id, slug, url, title, book_id, added_at, updated_at, sent_at, sent_chapter_count)
                VALUES ('novelmania', 'obra', 'https://exemplo.com/obra', '{title}', 'id-{title}',
                    '2026-11-18T00:00:00+00:00', '2026-11-18T00:00:00+00:00', '2026-11-19T00:00:00+00:00', 1);
                INSERT INTO chapters (novel_id, idx, url, title, html, downloaded_at)
                VALUES (1, 1, 'https://exemplo.com/obra/1', 'Capítulo 1', '<p>{title}</p>', '2026-11-18T00:00:00+00:00');
                """);
        return Assert.Single(store.GetNovels());
    }

    private static SqliteConnection Connect(string path)
    {
        var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        return db;
    }

    private static void Run(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
