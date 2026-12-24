using System.Globalization;
using Microsoft.Data.Sqlite;
using NovelShelf.Comics;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Html;
using NovelShelf.Core.Import;
using NovelShelf.Core.Sources;
using NovelShelf.Ebook;

namespace NovelShelf.Core.Library;

public sealed class LibraryStore
{
    public const int SchemaVersion = 11;
    internal const string NotABackup = "Este arquivo não é um backup do NovelShelf.";
    private const string CorruptBackup = "O banco deste backup está corrompido.";

    private readonly string _connectionString;
    private readonly TimeProvider _time;

    public LibraryStore(string databasePath, TimeProvider? time = null)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Pooling = false,
        }.ToString();
        _time = time ?? TimeProvider.System;
        Migrate();
    }

    public void SaveCopy(string path)
    {
        using var db = Open();
        Execute(db, "VACUUM INTO $path", ("$path", path));
    }

    public static void EnsureRestorable(string path)
    {
        try
        {
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                db.Open();
                if (ScalarLong(db, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'novels'") == 0)
                    throw new InvalidOperationException(NotABackup);
                if (ScalarLong(db, "PRAGMA user_version") > SchemaVersion)
                    throw new InvalidOperationException("Este backup é de uma versão mais nova do NovelShelf. Atualize o app e tente de novo.");
                using var check = Command(db, "PRAGMA integrity_check", []);
                if (check.ExecuteScalar() as string != "ok")
                    throw new InvalidOperationException(CorruptBackup);
            }

            var store = new LibraryStore(path);
            store.GetNovels();
            using var migrated = store.Open();
            // Estes campos viram nome de arquivo e de pasta; um backup adulterado poderia sair da pasta de dados.
            if (ScalarLong(migrated, """
                SELECT (SELECT COUNT(*) FROM novels WHERE instr(source_id || slug || book_id, '/') OR instr(source_id || slug || book_id, '\'))
                     + (SELECT COUNT(*) FROM novels WHERE source_id = 'local' AND (book_id = '' OR book_id GLOB '*[^0-9a-f]*'))
                     + (SELECT COUNT(*) FROM comic_chapters WHERE folder = '' OR folder GLOB '*[^0-9a-f]*')
                """) > 0)
                throw new InvalidOperationException(CorruptBackup);
        }
        catch (Exception e) when (e is SqliteException or FormatException or InvalidCastException)
        {
            throw new InvalidOperationException(CorruptBackup, e);
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Migrate()
    {
        using var db = Open();
        Execute(db, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS novels (
                id INTEGER PRIMARY KEY,
                source_id TEXT NOT NULL,
                slug TEXT NOT NULL,
                url TEXT NOT NULL,
                title TEXT NOT NULL,
                author TEXT,
                synopsis TEXT,
                cover_url TEXT,
                status TEXT,
                genres TEXT NOT NULL DEFAULT '',
                remote_chapter_count INTEGER,
                first_chapter_url TEXT,
                book_id TEXT NOT NULL,
                sent_chapter_count INTEGER NOT NULL DEFAULT 0,
                added_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                sent_at TEXT,
                UNIQUE (source_id, slug)
            );
            CREATE TABLE IF NOT EXISTS chapters (
                novel_id INTEGER NOT NULL REFERENCES novels(id) ON DELETE CASCADE,
                idx INTEGER NOT NULL,
                url TEXT NOT NULL,
                title TEXT NOT NULL,
                html TEXT NOT NULL,
                next_url TEXT,
                downloaded_at TEXT NOT NULL,
                PRIMARY KEY (novel_id, idx)
            );
            """);

        if (ScalarLong(db, "PRAGMA user_version") < 1)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN kind TEXT NOT NULL DEFAULT 'novel';
                ALTER TABLE novels ADD COLUMN remote_key TEXT;
                ALTER TABLE novels ADD COLUMN source_name TEXT;
                ALTER TABLE novels ADD COLUMN right_to_left INTEGER NOT NULL DEFAULT 0;
                CREATE TABLE comic_chapters (
                    novel_id INTEGER NOT NULL REFERENCES novels(id) ON DELETE CASCADE,
                    chapter_key TEXT NOT NULL,
                    title TEXT NOT NULL,
                    number REAL NOT NULL,
                    source_order INTEGER NOT NULL,
                    page_count INTEGER NOT NULL,
                    folder TEXT NOT NULL,
                    downloaded_at TEXT NOT NULL,
                    PRIMARY KEY (novel_id, chapter_key)
                );
                PRAGMA user_version = 1;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 2)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN comic_layout TEXT;
                PRAGMA user_version = 2;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 3)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN book_style TEXT;
                ALTER TABLE novels ADD COLUMN needs_resend INTEGER NOT NULL DEFAULT 0;
                PRAGMA user_version = 3;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 4)
        {
            Execute(db, """
                BEGIN;
                CREATE TABLE download_queue (
                    novel_id INTEGER PRIMARY KEY REFERENCES novels(id) ON DELETE CASCADE,
                    position INTEGER NOT NULL,
                    requested INTEGER NOT NULL,
                    done INTEGER NOT NULL,
                    paused INTEGER NOT NULL
                );
                PRAGMA user_version = 4;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 5)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN caught_up INTEGER NOT NULL DEFAULT 0;
                PRAGMA user_version = 5;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 6)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN volume_size INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE novels ADD COLUMN sent_volume_size INTEGER;
                UPDATE novels SET sent_volume_size = 0 WHERE sent_at IS NOT NULL;
                PRAGMA user_version = 6;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 7)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN resend_ranges TEXT;
                PRAGMA user_version = 7;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 8)
        {
            Execute(db, """
                BEGIN;
                CREATE TABLE IF NOT EXISTS comic_page_cuts (
                    novel_id INTEGER NOT NULL REFERENCES novels(id) ON DELETE CASCADE,
                    chapter_key TEXT NOT NULL,
                    page INTEGER NOT NULL,
                    cuts TEXT NOT NULL,
                    PRIMARY KEY (novel_id, chapter_key, page)
                );
                PRAGMA user_version = 8;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 9)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN language TEXT;
                PRAGMA user_version = 9;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 10)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN cleanup_rules TEXT;
                PRAGMA user_version = 10;
                COMMIT;
                """);
        }

        if (ScalarLong(db, "PRAGMA user_version") < 11)
        {
            Execute(db, """
                BEGIN;
                ALTER TABLE novels ADD COLUMN own_title TEXT;
                ALTER TABLE novels ADD COLUMN own_author TEXT;
                PRAGMA user_version = 11;
                COMMIT;
                """);
        }
    }

    public IReadOnlyDictionary<int, PageCuts> GetPageCuts(long novelId, string chapterKey)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT page, cuts FROM comic_page_cuts WHERE novel_id = $novel AND chapter_key = $chapter",
            [("$novel", novelId), ("$chapter", chapterKey)]);
        using var r = cmd.ExecuteReader();
        var cuts = new Dictionary<int, PageCuts>();
        while (r.Read())
            if (PageCuts.FromJson(r.GetString(1)) is { } page)
                cuts[r.GetInt32(0)] = page;
        return cuts;
    }

    public void SetPageCuts(long novelId, string chapterKey, int page, PageCuts? cuts)
    {
        using var db = Open();
        if (cuts is null)
            Execute(db, "DELETE FROM comic_page_cuts WHERE novel_id = $novel AND chapter_key = $chapter AND page = $page",
                ("$novel", novelId), ("$chapter", chapterKey), ("$page", page));
        else
            Execute(db, """
                INSERT INTO comic_page_cuts (novel_id, chapter_key, page, cuts) VALUES ($novel, $chapter, $page, $cuts)
                ON CONFLICT (novel_id, chapter_key, page) DO UPDATE SET cuts = excluded.cuts
                """, ("$novel", novelId), ("$chapter", chapterKey), ("$page", page), ("$cuts", cuts.Normalized().ToJson()));
        Execute(db, "UPDATE novels SET needs_resend = 1 WHERE id = $novel AND sent_at IS NOT NULL", ("$novel", novelId));
    }

    public ComicLayout GetComicLayout(long novelId)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT comic_layout FROM novels WHERE id = $id", [("$id", novelId)]);
        return ComicLayout.FromJson(cmd.ExecuteScalar() as string);
    }

    public void SetComicLayout(long novelId, ComicLayout layout)
    {
        using var db = Open();
        var json = layout == ComicLayout.Default ? null : layout.Normalized().ToJson();
        Execute(db, """
            UPDATE novels SET comic_layout = $layout,
                needs_resend = CASE WHEN sent_at IS NOT NULL AND comic_layout IS NOT $layout THEN 1 ELSE needs_resend END
            WHERE id = $id
            """, ("$layout", json), ("$id", novelId));
    }

    public BookStyle? GetBookStyle(long novelId)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT book_style FROM novels WHERE id = $id", [("$id", novelId)]);
        return BookStyle.FromJson(cmd.ExecuteScalar() as string);
    }

    public void SetBookStyle(long novelId, BookStyle? style)
    {
        using var db = Open();
        Execute(db, """
            UPDATE novels SET book_style = $style,
                needs_resend = CASE WHEN sent_at IS NOT NULL AND book_style IS NOT $style THEN 1 ELSE needs_resend END
            WHERE id = $id
            """, ("$style", style?.Normalized().ToJson()), ("$id", novelId));
    }

    public void SetOwnDetails(long novelId, string? title, string? author)
    {
        using var db = Open();
        Execute(db, """
            UPDATE novels SET own_title = NULLIF($title, title), own_author = NULLIF($author, author),
                needs_resend = CASE WHEN sent_at IS NOT NULL
                    AND (own_title IS NOT NULLIF($title, title) OR own_author IS NOT NULLIF($author, author)) THEN 1 ELSE needs_resend END
            WHERE id = $id
            """, ("$title", CleanDetail(title)), ("$author", CleanDetail(author)), ("$id", novelId));
    }

    private static string? CleanDetail(string? text)
    {
        var clean = string.Concat((text ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return clean.Length == 0 ? null : clean;
    }

    public string? GetCleanupRules(long novelId)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT cleanup_rules FROM novels WHERE id = $id", [("$id", novelId)]);
        return cmd.ExecuteScalar() as string;
    }

    public void SetCleanupRules(long novelId, string? rules)
    {
        var valid = CleanupRules.Parse(rules).Rules;
        using var db = Open();
        Execute(db, """
            UPDATE novels SET cleanup_rules = $rules,
                needs_resend = CASE WHEN sent_at IS NOT NULL AND cleanup_rules IS NOT $rules THEN 1 ELSE needs_resend END
            WHERE id = $id
            """, ("$rules", valid.Count == 0 ? null : string.Join('\n', valid)), ("$id", novelId));
    }

    public void MarkDefaultStyleChanged()
    {
        using var db = Open();
        Execute(db, "UPDATE novels SET needs_resend = 1 WHERE kind = 'novel' AND book_style IS NULL AND sent_at IS NOT NULL");
    }

    public LibraryNovel UpsertComic(ComicDetails details)
    {
        using var db = Open();
        var now = Stamp(_time.GetUtcNow());
        var existing = ScalarLong(db, "SELECT id FROM novels WHERE kind = 'comic' AND source_id = $source AND remote_key = $key",
            ("$source", details.SourceId), ("$key", details.Key));
        (string, object?)[] fields =
        [
            ("$source", details.SourceId),
            ("$sourceName", details.SourceName),
            ("$key", details.Key),
            ("$url", (details.WebUrl ?? new Uri("about:blank")).ToString()),
            ("$title", details.Title),
            ("$author", details.Author),
            ("$synopsis", details.Description),
            ("$status", details.Status),
            ("$genres", string.Join('\n', details.Genres)),
            ("$count", details.ChapterCount),
            ("$now", now),
        ];

        if (existing > 0)
        {
            Execute(db, """
                UPDATE novels SET source_name = $sourceName, url = $url, title = $title, author = $author,
                    synopsis = $synopsis, status = $status, genres = $genres, remote_chapter_count = $count,
                    updated_at = $now
                WHERE id = $id
                """, [.. fields, ("$id", existing)]);
            return QueryNovels(db, "WHERE n.id = $id", ("$id", existing)).Single();
        }

        Execute(db, """
            INSERT INTO novels (kind, source_id, source_name, remote_key, slug, url, title, author, synopsis, status,
                                genres, remote_chapter_count, book_id, added_at, updated_at)
            VALUES ('comic', $source, $sourceName, $key, $slug, $url, $title, $author, $synopsis, $status,
                    $genres, $count, $bookId, $now, $now)
            """, [.. fields, ("$slug", ComicSlug(details)), ("$bookId", Guid.NewGuid().ToString("N"))]);
        return QueryNovels(db, "WHERE n.id = last_insert_rowid()").Single();
    }

    public void SetRightToLeft(long novelId, bool rightToLeft)
    {
        using var db = Open();
        Execute(db, "UPDATE novels SET right_to_left = $rtl WHERE id = $id", ("$rtl", rightToLeft ? 1 : 0), ("$id", novelId));
    }

    public void AddComicChapter(long novelId, ComicChapterInfo chapter, int pageCount, string folder)
    {
        using var db = Open();
        var now = Stamp(_time.GetUtcNow());
        Execute(db, """
            INSERT INTO comic_chapters (novel_id, chapter_key, title, number, source_order, page_count, folder, downloaded_at)
            VALUES ($novel, $key, $title, $number, $order, $pages, $folder, $now)
            ON CONFLICT (novel_id, chapter_key) DO UPDATE SET
                title = excluded.title, number = excluded.number, source_order = excluded.source_order,
                page_count = excluded.page_count, folder = excluded.folder, downloaded_at = excluded.downloaded_at;
            UPDATE novels SET updated_at = $now WHERE id = $novel;
            """,
            ("$novel", novelId), ("$key", chapter.Key), ("$title", chapter.Name), ("$number", chapter.Number),
            ("$order", chapter.Order), ("$pages", pageCount), ("$folder", folder), ("$now", now));
    }

    public IReadOnlyList<StoredComicChapter> GetComicChapters(long novelId)
    {
        using var db = Open();
        using var cmd = Command(db, """
            SELECT novel_id, chapter_key, title, number, source_order, page_count, folder, downloaded_at
            FROM comic_chapters WHERE novel_id = $novel ORDER BY source_order, number
            """, [("$novel", novelId)]);
        using var r = cmd.ExecuteReader();
        var list = new List<StoredComicChapter>();
        while (r.Read())
        {
            list.Add(new StoredComicChapter(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetDouble(3),
                r.GetInt32(4), r.GetInt32(5), r.GetString(6), ParseStamp(r.GetString(7))));
        }
        return list;
    }

    public static string ComicSlug(ComicDetails details) => SlugFor(details.SourceId, details.Key, details.Title);

    private static string SlugFor(string sourceId, string key, string title)
    {
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{sourceId}\n{key}")))[..8];
        var normalized = title.Normalize(System.Text.NormalizationForm.FormD);
        var slug = new System.Text.StringBuilder();
        foreach (var c in normalized)
        {
            if (char.IsAsciiLetterOrDigit(c))
                slug.Append(char.ToLowerInvariant(c));
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
                     && slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        var text = slug.ToString().Trim('-');
        if (text.Length > 40)
            text = text[..40].TrimEnd('-');
        return text.Length == 0 ? hash : $"{text}-{hash}";
    }

    public LibraryNovel? FindLocal(string key)
    {
        using var db = Open();
        return QueryNovels(db, "WHERE n.source_id = $source AND n.remote_key = $key", ("$source", LibraryNovel.LocalSource), ("$key", key)).SingleOrDefault();
    }

    public LibraryNovel AddLocalBook(LocalBook book, string key)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var now = Stamp(_time.GetUtcNow());
        var bookId = Guid.NewGuid().ToString("N");
        var slug = SlugFor(LibraryNovel.LocalSource, key, book.Title);
        // Depois de "Trocar arquivo", a obra antiga continua com o slug que veio deste arquivo.
        if (ScalarLong(db, "SELECT COUNT(*) FROM novels WHERE source_id = $source AND slug = $slug", ("$source", LibraryNovel.LocalSource), ("$slug", slug)) > 0)
            slug = SlugFor(LibraryNovel.LocalSource, bookId, book.Title);
        Execute(db, """
            INSERT INTO novels (source_id, source_name, remote_key, slug, url, title, author, synopsis, language, book_id, added_at, updated_at)
            VALUES ($source, 'Arquivos locais', $key, $slug, 'about:blank', $title, $author, $synopsis, $language, $bookId, $now, $now)
            """,
            ("$source", LibraryNovel.LocalSource), ("$key", key), ("$slug", slug),
            ("$title", book.Title), ("$author", book.Author), ("$synopsis", book.Synopsis), ("$language", book.Language), ("$bookId", bookId), ("$now", now));
        var id = ScalarLong(db, "SELECT last_insert_rowid()");
        InsertLocalChapters(db, id, book, now);
        transaction.Commit();
        return QueryNovels(db, "WHERE n.id = $id", ("$id", id)).Single();
    }

    public LibraryNovel ReplaceLocalContent(long novelId, LocalBook book, string key)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var now = Stamp(_time.GetUtcNow());
        Execute(db, "DELETE FROM chapters WHERE novel_id = $novel", ("$novel", novelId));
        InsertLocalChapters(db, novelId, book, now);
        Execute(db, """
            UPDATE novels SET remote_key = $key, language = COALESCE($language, language), author = COALESCE(author, $author),
                synopsis = COALESCE(synopsis, $synopsis), updated_at = $now, resend_ranges = NULL,
                needs_resend = CASE WHEN sent_at IS NOT NULL THEN 1 ELSE needs_resend END
            WHERE id = $novel
            """,
            ("$key", key), ("$language", book.Language), ("$author", book.Author), ("$synopsis", book.Synopsis), ("$now", now), ("$novel", novelId));
        var work = QueryNovels(db, "WHERE n.id = $id", ("$id", novelId)).Single();
        transaction.Commit();
        return work;
    }

    private static void InsertLocalChapters(SqliteConnection db, long novelId, LocalBook book, string now)
    {
        foreach (var (index, chapter) in book.Chapters.Index())
            Execute(db, "INSERT INTO chapters (novel_id, idx, url, title, html, downloaded_at) VALUES ($novel, $idx, 'about:blank', $title, $html, $now)",
                ("$novel", novelId), ("$idx", index), ("$title", chapter.Title), ("$html", chapter.Html), ("$now", now));
    }

    public LibraryNovel? FindLocalComic(string fileHash)
    {
        using var db = Open();
        return QueryNovels(db, "WHERE n.source_id = $source AND n.id IN (SELECT novel_id FROM comic_chapters WHERE substr(chapter_key, 1, 65) = $prefix)",
            ("$source", LibraryNovel.LocalSource), ("$prefix", $"{fileHash}/")).FirstOrDefault();
    }

    internal LibraryNovel AddLocalComic(string key, string title, ComicFileInfo info, IReadOnlyList<ExtractedChapter> chapters, Action<long> placePages)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var now = Stamp(_time.GetUtcNow());
        var id = ScalarLong(db, "SELECT id FROM novels WHERE source_id = $source AND remote_key = $key", ("$source", LibraryNovel.LocalSource), ("$key", key));
        if (id == 0)
        {
            Execute(db, """
                INSERT INTO novels (kind, source_id, source_name, remote_key, slug, url, title, author, right_to_left, book_id, added_at, updated_at)
                VALUES ('comic', $source, 'Arquivos locais', $key, $slug, 'about:blank', $title, $author, $rtl, $bookId, $now, $now)
                """,
                ("$source", LibraryNovel.LocalSource), ("$key", key), ("$slug", SlugFor(LibraryNovel.LocalSource, key, title)), ("$title", title),
                ("$author", info.Author), ("$rtl", info.RightToLeft ? 1 : 0), ("$bookId", Guid.NewGuid().ToString("N")), ("$now", now));
            id = ScalarLong(db, "SELECT last_insert_rowid()");
        }
        foreach (var chapter in chapters)
            Execute(db, """
                INSERT INTO comic_chapters (novel_id, chapter_key, title, number, source_order, page_count, folder, downloaded_at)
                VALUES ($novel, $key, $title, $number, 0, $pages, $folder, $now)
                """,
                ("$novel", id), ("$key", chapter.Key), ("$title", chapter.Title), ("$number", info.Number),
                ("$pages", chapter.PageCount), ("$folder", ComicDownloader.FolderFor(chapter.Key)), ("$now", now));

        var ordered = new List<(string Key, string Title, double Number)>();
        using (var cmd = Command(db, "SELECT chapter_key, title, number FROM comic_chapters WHERE novel_id = $novel", [("$novel", id)]))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                ordered.Add((r.GetString(0), r.GetString(1), r.GetDouble(2)));
        ordered = ordered.OrderBy(c => c.Number).ThenBy(c => c.Title, ComicArchive.NaturalOrder).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        foreach (var (index, chapter) in ordered.Index())
            Execute(db, "UPDATE comic_chapters SET source_order = $order WHERE novel_id = $novel AND chapter_key = $key",
                ("$order", index), ("$novel", id), ("$key", chapter.Key));

        // sent_chapter_count conta do começo da obra: um capítulo que entra antes desse ponto desloca o que já foi enviado.
        var added = chapters.Select(c => c.Key).ToHashSet();
        var first = ordered.FindIndex(c => added.Contains(c.Key));
        if (first < ScalarLong(db, "SELECT sent_chapter_count FROM novels WHERE id = $novel", ("$novel", id)))
            MarkResend(db, id, [new ChapterRange(first, ordered.Count)]);
        Execute(db, "UPDATE novels SET updated_at = $now WHERE id = $novel", ("$now", now), ("$novel", id));

        var work = QueryNovels(db, "WHERE n.id = $id", ("$id", id)).Single();
        placePages(id);
        transaction.Commit();
        return work;
    }

    public LibraryNovel Upsert(NovelDetails details)
    {
        using var db = Open();
        var now = Stamp(_time.GetUtcNow());
        Execute(db, """
            INSERT INTO novels (source_id, slug, url, title, author, synopsis, cover_url, status, genres,
                                remote_chapter_count, first_chapter_url, book_id, added_at, updated_at)
            VALUES ($source, $slug, $url, $title, $author, $synopsis, $cover, $status, $genres,
                    $count, $first, $bookId, $now, $now)
            ON CONFLICT (source_id, slug) DO UPDATE SET
                url = excluded.url,
                title = excluded.title,
                author = excluded.author,
                synopsis = excluded.synopsis,
                cover_url = excluded.cover_url,
                status = excluded.status,
                genres = excluded.genres,
                remote_chapter_count = excluded.remote_chapter_count,
                first_chapter_url = excluded.first_chapter_url,
                updated_at = excluded.updated_at;
            """,
            ("$source", details.SourceId),
            ("$slug", details.Slug),
            ("$url", details.Url.ToString()),
            ("$title", details.Title),
            ("$author", details.Author),
            ("$synopsis", details.Synopsis),
            ("$cover", details.CoverUrl?.ToString()),
            ("$status", details.Status),
            ("$genres", string.Join('\n', details.Genres)),
            ("$count", details.ChapterCount),
            ("$first", details.FirstChapterUrl?.ToString()),
            ("$bookId", Guid.NewGuid().ToString("N")),
            ("$now", now));

        return QueryNovels(db, "WHERE n.source_id = $source AND n.slug = $slug",
            ("$source", details.SourceId), ("$slug", details.Slug)).Single();
    }

    public IReadOnlyList<LibraryNovel> GetNovels()
    {
        using var db = Open();
        return QueryNovels(db, "ORDER BY n.updated_at DESC");
    }

    public LibraryNovel? GetNovel(long id)
    {
        using var db = Open();
        return QueryNovels(db, "WHERE n.id = $id", ("$id", id)).SingleOrDefault();
    }

    public void DeleteNovel(long id)
    {
        using var db = Open();
        Execute(db, "DELETE FROM novels WHERE id = $id", ("$id", id));
    }

    public void AddChapter(long novelId, int index, ChapterPage page)
    {
        using var db = Open();
        var now = Stamp(_time.GetUtcNow());
        Execute(db, """
            INSERT INTO chapters (novel_id, idx, url, title, html, next_url, downloaded_at)
            VALUES ($novel, $idx, $url, $title, $html, $next, $now)
            ON CONFLICT (novel_id, idx) DO UPDATE SET
                url = excluded.url, title = excluded.title, html = excluded.html,
                next_url = excluded.next_url, downloaded_at = excluded.downloaded_at;
            UPDATE novels SET updated_at = $now WHERE id = $novel;
            """,
            ("$novel", novelId),
            ("$idx", index),
            ("$url", page.Url.ToString()),
            ("$title", page.Title),
            ("$html", page.Html),
            ("$next", page.NextUrl?.ToString()),
            ("$now", now));
    }

    public void SetNextUrl(long novelId, int index, Uri? nextUrl)
    {
        using var db = Open();
        Execute(db, "UPDATE chapters SET next_url = $next WHERE novel_id = $novel AND idx = $idx",
            ("$next", nextUrl?.ToString()), ("$novel", novelId), ("$idx", index));
    }

    public StoredChapter? GetFirstChapter(long novelId)
    {
        using var db = Open();
        return QueryChapters(db, "WHERE novel_id = $novel ORDER BY idx LIMIT 1", ("$novel", novelId))
            .SingleOrDefault();
    }

    public StoredChapter? GetLastChapter(long novelId)
    {
        using var db = Open();
        return QueryChapters(db, "WHERE novel_id = $novel ORDER BY idx DESC LIMIT 1", ("$novel", novelId))
            .SingleOrDefault();
    }

    public IReadOnlyList<StoredChapter> GetChapters(long novelId)
    {
        using var db = Open();
        return QueryChapters(db, "WHERE novel_id = $novel ORDER BY idx", ("$novel", novelId));
    }

    public void SaveDownloadQueue(IReadOnlyList<QueuedDownload> queue)
    {
        using var db = Open();
        Execute(db, "BEGIN; DELETE FROM download_queue;");
        for (var i = 0; i < queue.Count; i++)
        {
            var q = queue[i];
            Execute(db, """
                INSERT INTO download_queue (novel_id, position, requested, done, paused)
                SELECT $novel, $pos, $requested, $done, $paused WHERE EXISTS (SELECT 1 FROM novels WHERE id = $novel)
                """, ("$novel", q.NovelId), ("$pos", i), ("$requested", q.Requested), ("$done", q.Done), ("$paused", q.Paused ? 1 : 0));
        }
        Execute(db, "COMMIT");
    }

    public IReadOnlyList<QueuedDownload> LoadDownloadQueue()
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT novel_id, requested, done, paused FROM download_queue ORDER BY position", []);
        using var r = cmd.ExecuteReader();
        var list = new List<QueuedDownload>();
        while (r.Read())
            list.Add(new QueuedDownload(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3) != 0));
        return list;
    }

    public void SetVolumeSize(long novelId, int volumeSize)
    {
        using var db = Open();
        Execute(db, "UPDATE novels SET volume_size = $size WHERE id = $id", ("$size", Math.Max(0, volumeSize)), ("$id", novelId));
    }

    public void SetCaughtUp(long novelId, bool caughtUp)
    {
        using var db = Open();
        Execute(db, "UPDATE novels SET caught_up = $value WHERE id = $id", ("$value", caughtUp ? 1 : 0), ("$id", novelId));
    }

    public void MarkSent(long novelId, int chapterCount)
    {
        using var db = Open();
        Execute(db, """
            UPDATE novels SET sent_chapter_count = $count, sent_at = $now, needs_resend = 0, sent_volume_size = volume_size,
                resend_ranges = NULL
            WHERE id = $novel
            """, ("$count", chapterCount), ("$now", Stamp(_time.GetUtcNow())), ("$novel", novelId));
    }

    public void MarkResendAll(long novelId)
    {
        using var db = Open();
        Execute(db, "UPDATE novels SET needs_resend = 1 WHERE id = $novel AND sent_at IS NOT NULL", ("$novel", novelId));
    }

    public void MarkResend(long novelId, IEnumerable<ChapterRange> ranges)
    {
        using var db = Open();
        MarkResend(db, novelId, ranges);
    }

    private static void MarkResend(SqliteConnection db, long novelId, IEnumerable<ChapterRange> ranges)
    {
        using var current = Command(db, "SELECT resend_ranges FROM novels WHERE id = $novel AND sent_at IS NOT NULL", [("$novel", novelId)]);
        var value = current.ExecuteScalar();
        if (value is null)
            return;
        var merged = ChapterRange.Merge(ChapterRange.Parse(value as string).Concat(ranges));
        Execute(db, "UPDATE novels SET resend_ranges = $ranges WHERE id = $novel",
            ("$ranges", ChapterRange.Format(merged)), ("$novel", novelId));
    }

    private static List<LibraryNovel> QueryNovels(SqliteConnection db, string tail, params (string, object?)[] args)
    {
        using var cmd = Command(db, $"""
            SELECT n.id, n.source_id, n.slug, n.url, COALESCE(n.own_title, n.title), COALESCE(n.own_author, n.author), n.synopsis, n.cover_url, n.status,
                   n.genres, n.remote_chapter_count, n.first_chapter_url, n.book_id,
                   (SELECT COUNT(*) FROM chapters c WHERE c.novel_id = n.id)
                     + (SELECT COUNT(*) FROM comic_chapters cc WHERE cc.novel_id = n.id),
                   n.sent_chapter_count, n.added_at, n.updated_at, n.sent_at,
                   n.kind, n.remote_key, n.source_name, n.right_to_left, n.needs_resend, n.caught_up,
                   n.volume_size, n.sent_volume_size, n.resend_ranges, n.language, n.title, n.author
            FROM novels n
            {tail}
            """, args);
        using var r = cmd.ExecuteReader();
        var list = new List<LibraryNovel>();
        while (r.Read())
        {
            list.Add(new LibraryNovel(
                Id: r.GetInt64(0),
                SourceId: r.GetString(1),
                Slug: r.GetString(2),
                Url: new Uri(r.GetString(3)),
                Title: r.GetString(4),
                Author: NullableString(r, 5),
                Synopsis: NullableString(r, 6),
                CoverUrl: NullableUri(r, 7),
                Status: NullableString(r, 8),
                Genres: r.GetString(9).Split('\n', StringSplitOptions.RemoveEmptyEntries),
                RemoteChapterCount: r.IsDBNull(10) ? null : r.GetInt32(10),
                FirstChapterUrl: NullableUri(r, 11),
                BookId: r.GetString(12),
                DownloadedChapters: r.GetInt32(13),
                SentChapterCount: r.GetInt32(14),
                AddedAt: ParseStamp(r.GetString(15)),
                UpdatedAt: ParseStamp(r.GetString(16)),
                SentAt: r.IsDBNull(17) ? null : ParseStamp(r.GetString(17)),
                Kind: r.GetString(18) == "comic" ? WorkKind.Comic : WorkKind.Novel,
                RemoteKey: NullableString(r, 19),
                SourceName: NullableString(r, 20),
                RightToLeft: r.GetInt64(21) != 0,
                NeedsResend: r.GetInt64(22) != 0,
                CaughtUp: r.GetInt64(23) != 0,
                VolumeSize: r.GetInt32(24),
                SentVolumeSize: r.IsDBNull(25) ? null : r.GetInt32(25),
                ResendRanges: ChapterRange.Parse(NullableString(r, 26)),
                Language: NullableString(r, 27),
                SourceTitle: r.GetString(28),
                SourceAuthor: NullableString(r, 29)));
        }
        return list;
    }

    private static List<StoredChapter> QueryChapters(SqliteConnection db, string tail, params (string, object?)[] args)
    {
        using var cmd = Command(db, $"SELECT novel_id, idx, url, title, html, next_url, downloaded_at FROM chapters {tail}", args);
        using var r = cmd.ExecuteReader();
        var list = new List<StoredChapter>();
        while (r.Read())
        {
            list.Add(new StoredChapter(
                NovelId: r.GetInt64(0),
                Index: r.GetInt32(1),
                Url: new Uri(r.GetString(2)),
                Title: r.GetString(3),
                Html: r.GetString(4),
                NextUrl: NullableUri(r, 5),
                DownloadedAt: ParseStamp(r.GetString(6))));
        }
        return list;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static void Execute(SqliteConnection db, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(db, sql, args);
        cmd.ExecuteNonQuery();
    }

    private static long ScalarLong(SqliteConnection db, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(db, sql, args);
        return cmd.ExecuteScalar() is { } value and not DBNull ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : 0;
    }

    private static string? NullableString(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static Uri? NullableUri(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : new Uri(r.GetString(i));
    private static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseStamp(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
