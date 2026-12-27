using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SnatchIt.Core.Library;

/// <summary>
/// SQLite-backed capture history with FTS5 full-text search over OCR text, titles, file names, tags and notes.
/// Thread-safe: every call opens a pooled connection.
/// </summary>
public sealed class CaptureLibrary
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;

    public string DatabasePath { get; }

    public event EventHandler? Changed;

    public CaptureLibrary(string databasePath)
    {
        DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
        }.ToString();
        Migrate();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        using (var wal = c.CreateCommand()) { wal.CommandText = "PRAGMA journal_mode = WAL;"; wal.ExecuteNonQuery(); }
        long version;
        using (var v = c.CreateCommand()) { v.CommandText = "PRAGMA user_version;"; version = (long)(v.ExecuteScalar() ?? 0L); }
        if (version >= SchemaVersion) return;

        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS captures (
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                kind          INTEGER NOT NULL,
                file_path     TEXT NOT NULL UNIQUE COLLATE NOCASE,
                project_path  TEXT,
                thumb_path    TEXT,
                title         TEXT NOT NULL DEFAULT '',
                created_utc   TEXT NOT NULL,
                modified_utc  TEXT NOT NULL,
                width         INTEGER NOT NULL DEFAULT 0,
                height        INTEGER NOT NULL DEFAULT 0,
                duration_ms   INTEGER NOT NULL DEFAULT 0,
                file_size     INTEGER NOT NULL DEFAULT 0,
                source_app    TEXT,
                source_title  TEXT,
                favorite      INTEGER NOT NULL DEFAULT 0,
                ocr_text      TEXT,
                notes         TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_captures_created ON captures(created_utc);
            CREATE TABLE IF NOT EXISTS tags (
                id   INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE COLLATE NOCASE
            );
            CREATE TABLE IF NOT EXISTS capture_tags (
                capture_id INTEGER NOT NULL REFERENCES captures(id) ON DELETE CASCADE,
                tag_id     INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                PRIMARY KEY (capture_id, tag_id)
            );
            CREATE TABLE IF NOT EXISTS collections (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                name        TEXT NOT NULL UNIQUE COLLATE NOCASE,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS collection_items (
                collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
                capture_id    INTEGER NOT NULL REFERENCES captures(id) ON DELETE CASCADE,
                position      INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (collection_id, capture_id)
            );
            CREATE VIRTUAL TABLE IF NOT EXISTS captures_fts USING fts5(
                title, filename, ocr_text, tags, notes, app,
                tokenize = 'unicode61 remove_diacritics 2'
            );
            PRAGMA user_version = 1;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // ------------------------------------------------------------------ CRUD

    /// <summary>
    /// Saves a capture SnatchIt just made. The background folder scan may already have indexed the file, so an
    /// existing row for the same path is updated instead (keeping its star, tags and notes).
    /// </summary>
    public long Add(CaptureItem item)
    {
        if (TryInsert(item)) return item.Id;
        var old = GetByPath(item.FilePath) ?? throw new InvalidOperationException("Couldn't add " + item.FilePath + " to the library.");
        item.Id = old.Id;
        item.Favorite |= old.Favorite;
        item.Notes ??= old.Notes;
        item.OcrText ??= old.OcrText;
        item.Tags = item.Tags.Union(old.Tags, StringComparer.OrdinalIgnoreCase).ToList();
        Update(item);
        return item.Id;
    }

    /// <summary>Adds the capture unless its file is already in the library.</summary>
    public bool TryInsert(CaptureItem item)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO captures (kind, file_path, project_path, thumb_path, title, created_utc, modified_utc, width, height,
                                  duration_ms, file_size, source_app, source_title, favorite, ocr_text, notes)
            VALUES ($kind, $path, $proj, $thumb, $title, $created, $modified, $w, $h, $dur, $size, $app, $stitle, $fav, $ocr, $notes);
            SELECT last_insert_rowid();
            """;
        BindItem(cmd, item);
        try { item.Id = (long)cmd.ExecuteScalar()!; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return false; }
        SetTagsInternal(c, tx, item.Id, item.Tags);
        UpdateFts(c, tx, item.Id);
        tx.Commit();
        OnChanged();
        return true;
    }

    public void Update(CaptureItem item)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE captures SET kind=$kind, file_path=$path, project_path=$proj, thumb_path=$thumb, title=$title, created_utc=$created,
                modified_utc=$modified, width=$w, height=$h, duration_ms=$dur, file_size=$size, source_app=$app, source_title=$stitle,
                favorite=$fav, ocr_text=$ocr, notes=$notes
            WHERE id=$id;
            """;
        BindItem(cmd, item);
        cmd.Parameters.AddWithValue("$id", item.Id);
        if (cmd.ExecuteNonQuery() == 0) throw new KeyNotFoundException($"Capture {item.Id} not found.");
        SetTagsInternal(c, tx, item.Id, item.Tags);
        UpdateFts(c, tx, item.Id);
        tx.Commit();
        OnChanged();
    }

    private static void BindItem(SqliteCommand cmd, CaptureItem i)
    {
        cmd.Parameters.AddWithValue("$kind", (int)i.Kind);
        cmd.Parameters.AddWithValue("$path", i.FilePath);
        cmd.Parameters.AddWithValue("$proj", (object?)i.ProjectPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thumb", (object?)i.ThumbnailPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", i.Title ?? "");
        cmd.Parameters.AddWithValue("$created", ToDb(i.CreatedUtc));
        cmd.Parameters.AddWithValue("$modified", ToDb(i.ModifiedUtc));
        cmd.Parameters.AddWithValue("$w", i.Width);
        cmd.Parameters.AddWithValue("$h", i.Height);
        cmd.Parameters.AddWithValue("$dur", i.DurationMs);
        cmd.Parameters.AddWithValue("$size", i.FileSize);
        cmd.Parameters.AddWithValue("$app", (object?)i.SourceApp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$stitle", (object?)i.SourceTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fav", i.Favorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$ocr", (object?)i.OcrText ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", (object?)i.Notes ?? DBNull.Value);
    }

    public CaptureItem? Get(long id) => Query("WHERE c.id = $id", p => p.AddWithValue("$id", id)).FirstOrDefault();

    public CaptureItem? GetByPath(string path) => Query("WHERE c.file_path = $p", p => p.AddWithValue("$p", path)).FirstOrDefault();

    public void Delete(long id)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, tx, "DELETE FROM captures_fts WHERE rowid = $id", ("$id", id));
        Exec(c, tx, "DELETE FROM captures WHERE id = $id", ("$id", id));
        Exec(c, tx, "DELETE FROM tags WHERE id NOT IN (SELECT tag_id FROM capture_tags)");
        tx.Commit();
        OnChanged();
    }

    public void SetFavorite(long id, bool favorite)
    {
        using var c = Open();
        Exec(c, null, "UPDATE captures SET favorite = $f WHERE id = $id", ("$f", favorite ? 1 : 0), ("$id", id));
        OnChanged();
    }

    public void SetOcrText(long id, string? text)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, tx, "UPDATE captures SET ocr_text = $t WHERE id = $id", ("$t", (object?)text ?? DBNull.Value), ("$id", id));
        UpdateFts(c, tx, id);
        tx.Commit();
        OnChanged();
    }

    public void SetTags(long id, IEnumerable<string> tags)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        SetTagsInternal(c, tx, id, tags);
        UpdateFts(c, tx, id);
        tx.Commit();
        OnChanged();
    }

    private static void SetTagsInternal(SqliteConnection c, SqliteTransaction tx, long id, IEnumerable<string> tags)
    {
        var clean = tags.Select(NormalizeTag).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Exec(c, tx, "DELETE FROM capture_tags WHERE capture_id = $id", ("$id", id));
        foreach (var t in clean)
        {
            Exec(c, tx, "INSERT OR IGNORE INTO tags(name) VALUES ($n)", ("$n", t));
            Exec(c, tx, "INSERT OR IGNORE INTO capture_tags(capture_id, tag_id) SELECT $id, id FROM tags WHERE name = $n", ("$id", id), ("$n", t));
        }
        Exec(c, tx, "DELETE FROM tags WHERE id NOT IN (SELECT tag_id FROM capture_tags)");
    }

    public static string NormalizeTag(string tag) => tag.Trim().TrimStart('#').Trim();

    private static void UpdateFts(SqliteConnection c, SqliteTransaction tx, long id)
    {
        Exec(c, tx, "DELETE FROM captures_fts WHERE rowid = $id", ("$id", id));
        string fileName;
        using (var pc = c.CreateCommand())
        {
            pc.Transaction = tx;
            pc.CommandText = "SELECT file_path FROM captures WHERE id = $id";
            pc.Parameters.AddWithValue("$id", id);
            var path = pc.ExecuteScalar() as string ?? "";
            fileName = Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/').Last());
        }
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO captures_fts(rowid, title, filename, ocr_text, tags, notes, app)
            SELECT c.id, c.title, $fname, COALESCE(c.ocr_text, ''),
                   COALESCE((SELECT group_concat(t.name, ' ') FROM capture_tags ct JOIN tags t ON t.id = ct.tag_id WHERE ct.capture_id = c.id), ''),
                   COALESCE(c.notes, ''), COALESCE(c.source_app, '') || ' ' || COALESCE(c.source_title, '')
            FROM captures c WHERE c.id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$fname", fileName);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ Search

    public List<CaptureItem> Search(SearchQuery q, LibrarySort sort = LibrarySort.Newest, int limit = 500, int offset = 0)
    {
        var where = new List<string>();
        var binds = new List<(string, object)>();
        string? match = q.ToFtsMatch();
        string join = "";
        if (match != null)
        {
            join = "JOIN captures_fts f ON f.rowid = c.id";
            where.Add("captures_fts MATCH $match");
            binds.Add(("$match", match));
        }
        else if (q.ExcludedTerms.Count > 0)
        {
            // Exclusions alone: filter out rows whose FTS document matches any excluded term.
            var ex = string.Join(" OR ", q.ExcludedTerms.SelectMany(SearchQuery.SplitFtsTokens).Select(t => $"\"{t}\"*"));
            if (ex.Length > 0)
            {
                where.Add("c.id NOT IN (SELECT rowid FROM captures_fts WHERE captures_fts MATCH $exmatch)");
                binds.Add(("$exmatch", ex));
            }
        }
        for (int i = 0; i < q.Tags.Count; i++)
        {
            where.Add($"EXISTS (SELECT 1 FROM capture_tags ct JOIN tags t ON t.id = ct.tag_id WHERE ct.capture_id = c.id AND t.name = $tag{i})");
            binds.Add(($"$tag{i}", SearchTagValue(q.Tags[i])));
        }
        if (q.Kinds.Count > 0) where.Add($"c.kind IN ({string.Join(',', q.Kinds.Select(k => (int)k))})");
        if (q.FavoritesOnly) where.Add("c.favorite = 1");
        if (q.App != null) { where.Add("(c.source_app LIKE $app ESCAPE '\\' OR c.source_title LIKE $app ESCAPE '\\')"); binds.Add(("$app", "%" + EscapeLike(q.App) + "%")); }
        if (q.Collection != null)
        {
            where.Add("EXISTS (SELECT 1 FROM collection_items ci JOIN collections co ON co.id = ci.collection_id WHERE ci.capture_id = c.id AND co.name = $coll)");
            binds.Add(("$coll", q.Collection));
        }
        if (q.FromUtc is { } from) { where.Add("c.created_utc >= $from"); binds.Add(("$from", ToDb(from))); }
        if (q.ToUtc is { } to) { where.Add("c.created_utc < $to"); binds.Add(("$to", ToDb(to))); }

        string order = sort switch
        {
            LibrarySort.Oldest => "c.created_utc ASC",
            LibrarySort.Largest => "c.file_size DESC",
            LibrarySort.Name => "c.title COLLATE NOCASE ASC",
            LibrarySort.Relevance when match != null => "bm25(captures_fts, 4.0, 3.0, 1.0, 3.0, 1.0, 1.0), c.created_utc DESC",
            _ => "c.created_utc DESC",
        };

        string sql = (where.Count > 0 ? join + " WHERE " + string.Join(" AND ", where) : join) + $" ORDER BY {order} LIMIT $limit OFFSET $offset";
        binds.Add(("$limit", limit));
        binds.Add(("$offset", offset));
        return Query(sql, p => { foreach (var (k, v) in binds) p.AddWithValue(k, v); });
    }

    private static string SearchTagValue(string tag) => NormalizeTag(tag);

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public List<CaptureItem> All() => Query("ORDER BY c.created_utc DESC", _ => { });

    private List<CaptureItem> Query(string tail, Action<SqliteParameterCollection> bind)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT c.id, c.kind, c.file_path, c.project_path, c.thumb_path, c.title, c.created_utc, c.modified_utc, c.width, c.height,
                   c.duration_ms, c.file_size, c.source_app, c.source_title, c.favorite, c.ocr_text, c.notes,
                   (SELECT group_concat(t.name, char(31)) FROM capture_tags ct JOIN tags t ON t.id = ct.tag_id WHERE ct.capture_id = c.id)
            FROM captures c {tail}
            """;
        bind(cmd.Parameters);
        var list = new List<CaptureItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new CaptureItem
            {
                Id = r.GetInt64(0),
                Kind = (CaptureKind)r.GetInt32(1),
                FilePath = r.GetString(2),
                ProjectPath = r.IsDBNull(3) ? null : r.GetString(3),
                ThumbnailPath = r.IsDBNull(4) ? null : r.GetString(4),
                Title = r.GetString(5),
                CreatedUtc = FromDb(r.GetString(6)),
                ModifiedUtc = FromDb(r.GetString(7)),
                Width = r.GetInt32(8),
                Height = r.GetInt32(9),
                DurationMs = r.GetInt64(10),
                FileSize = r.GetInt64(11),
                SourceApp = r.IsDBNull(12) ? null : r.GetString(12),
                SourceTitle = r.IsDBNull(13) ? null : r.GetString(13),
                Favorite = r.GetInt32(14) != 0,
                OcrText = r.IsDBNull(15) ? null : r.GetString(15),
                Notes = r.IsDBNull(16) ? null : r.GetString(16),
                Tags = r.IsDBNull(17) ? new List<string>() : r.GetString(17).Split('\u001f').OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            });
        }
        return list;
    }

    // ------------------------------------------------------------------ Tags & collections

    public List<(string Tag, int Count)> AllTags()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT t.name, COUNT(ct.capture_id) FROM tags t LEFT JOIN capture_tags ct ON ct.tag_id = t.id GROUP BY t.id ORDER BY t.name COLLATE NOCASE";
        var list = new List<(string, int)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetInt32(1)));
        return list;
    }

    public long CreateCollection(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Collection name is required.", nameof(name));
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO collections(name, created_utc) VALUES ($n, $t); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$t", ToDb(DateTime.UtcNow));
        try
        {
            var id = (long)cmd.ExecuteScalar()!;
            OnChanged();
            return id;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException($"A collection named '{name}' already exists.", ex);
        }
    }

    public void RenameCollection(long id, string name)
    {
        using var c = Open();
        Exec(c, null, "UPDATE collections SET name = $n WHERE id = $id", ("$n", name.Trim()), ("$id", id));
        OnChanged();
    }

    public void DeleteCollection(long id)
    {
        using var c = Open();
        Exec(c, null, "DELETE FROM collections WHERE id = $id", ("$id", id));
        OnChanged();
    }

    public void AddToCollection(long collectionId, long captureId)
    {
        using var c = Open();
        Exec(c, null, "INSERT OR IGNORE INTO collection_items(collection_id, capture_id, position) VALUES ($c, $i, (SELECT COALESCE(MAX(position), 0) + 1 FROM collection_items WHERE collection_id = $c))",
            ("$c", collectionId), ("$i", captureId));
        OnChanged();
    }

    public void RemoveFromCollection(long collectionId, long captureId)
    {
        using var c = Open();
        Exec(c, null, "DELETE FROM collection_items WHERE collection_id = $c AND capture_id = $i", ("$c", collectionId), ("$i", captureId));
        OnChanged();
    }

    public List<Collection> Collections()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT co.id, co.name, co.created_utc, (SELECT COUNT(*) FROM collection_items ci WHERE ci.collection_id = co.id) FROM collections co ORDER BY co.name COLLATE NOCASE";
        var list = new List<Collection>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new Collection(r.GetInt64(0), r.GetString(1), FromDb(r.GetString(2)), r.GetInt32(3)));
        return list;
    }

    public HashSet<long> CollectionIdsFor(long captureId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT collection_id FROM collection_items WHERE capture_id = $i";
        cmd.Parameters.AddWithValue("$i", captureId);
        var set = new HashSet<long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetInt64(0));
        return set;
    }

    public HashSet<long> CaptureIdsInAnyCollection()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT capture_id FROM collection_items";
        var set = new HashSet<long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetInt64(0));
        return set;
    }

    public LibraryStats Stats()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(file_size),0), SUM(kind=0), SUM(kind=1), SUM(kind=2), SUM(kind=3) FROM captures";
        using var r = cmd.ExecuteReader();
        r.Read();
        int Int(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
        return new LibraryStats(Int(0), r.GetInt64(1), Int(2), Int(3), Int(4), Int(5));
    }

    // ------------------------------------------------------------------ helpers

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }

    private static string ToDb(DateTime utc) =>
        DateTime.SpecifyKind(utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc, DateTimeKind.Utc)
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static DateTime FromDb(string s) =>
        DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
