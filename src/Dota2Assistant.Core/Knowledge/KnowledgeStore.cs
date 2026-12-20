using Microsoft.Data.Sqlite;

namespace Dota2Assistant.Core.Knowledge;

/// <summary>What one source holds in the index, for the status page.</summary>
public sealed record KnowledgeSourceInfo(string Source, string Model, string Detail, int Chunks, DateTimeOffset BuiltAt);

/// <summary>
/// The vector store: the notes and their embeddings in one SQLite file (%LOCALAPPDATA%\Dota2Assistant\knowledge.db).
///
/// The search is "brute force": compare the question with every note. With a few hundred to a few thousand notes that
/// takes well under a millisecond, so a vector database or an approximate index (HNSW and the like) would only add
/// moving parts. They start to pay off around a million vectors.
/// </summary>
public sealed class KnowledgeStore
{
    private readonly string _connectionString;
    private readonly Lock _lock = new();
    // All notes with normalized vectors, loaded on the first search and dropped after every write.
    private List<(KnowledgeChunk Chunk, float[] Vector, string Model)>? _cache;

    public KnowledgeStore(string path)
    {
        Path = path;
        if (System.IO.Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        // Pooling off, so the file is closed after each use and can be deleted or replaced by hand.
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        Execute("""
            CREATE TABLE IF NOT EXISTS chunks (
                id        TEXT PRIMARY KEY,
                source    TEXT NOT NULL,
                hero_id   INTEGER NULL,
                title     TEXT NOT NULL,
                text      TEXT NOT NULL,
                model     TEXT NOT NULL,
                embedding BLOB NOT NULL
            );
            CREATE INDEX IF NOT EXISTS chunks_source ON chunks(source);
            CREATE TABLE IF NOT EXISTS sources (
                source   TEXT PRIMARY KEY,
                model    TEXT NOT NULL,
                detail   TEXT NOT NULL,
                built_at TEXT NOT NULL
            );
            """);
    }

    public string Path { get; }

    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "knowledge.db");

    /// <summary>
    /// Replaces every note of one source in a single transaction, so a search never sees half an index and a failed
    /// rebuild leaves the old notes in place.
    /// </summary>
    public void ReplaceSource(string source, string model, string detail, IReadOnlyList<KnowledgeChunk> chunks,
        IReadOnlyList<float[]> vectors, DateTimeOffset builtAt)
    {
        if (chunks.Count != vectors.Count) throw new ArgumentException("One vector per note is needed.");
        lock (_lock)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            Command(db, tx, "DELETE FROM chunks WHERE source = $source", ("$source", source)).ExecuteNonQuery();

            using var insert = Command(db, tx, """
                INSERT OR REPLACE INTO chunks (id, source, hero_id, title, text, model, embedding)
                VALUES ($id, $source, $hero, $title, $text, $model, $embedding)
                """);
            var p = new[] { "$id", "$source", "$hero", "$title", "$text", "$model", "$embedding" }
                .ToDictionary(n => n, n => insert.Parameters.Add(new SqliteParameter { ParameterName = n }));
            for (var i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                p["$id"].Value = c.Id;
                p["$source"].Value = source;
                p["$hero"].Value = c.HeroId is { } h ? h : DBNull.Value;
                p["$title"].Value = c.Title;
                p["$text"].Value = c.Text;
                p["$model"].Value = model;
                // Normalized once here, so every search is a plain dot product.
                p["$embedding"].Value = VectorMath.ToBytes(VectorMath.Normalize(vectors[i]));
                insert.ExecuteNonQuery();
            }

            Command(db, tx, """
                INSERT OR REPLACE INTO sources (source, model, detail, built_at) VALUES ($source, $model, $detail, $built)
                """, ("$source", source), ("$model", model), ("$detail", detail), ("$built", builtAt.ToString("O"))).ExecuteNonQuery();
            tx.Commit();
            _cache = null;
        }
    }

    /// <summary>Every source in the index, with its note count.</summary>
    public IReadOnlyList<KnowledgeSourceInfo> Sources()
    {
        lock (_lock)
        {
            using var db = Open();
            using var cmd = Command(db, null, """
                SELECT s.source, s.model, s.detail, s.built_at, (SELECT COUNT(*) FROM chunks c WHERE c.source = s.source)
                FROM sources s ORDER BY s.source
                """);
            using var r = cmd.ExecuteReader();
            var list = new List<KnowledgeSourceInfo>();
            while (r.Read())
                list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(4), DateTimeOffset.Parse(r.GetString(3))));
            return list;
        }
    }

    public int Count => Load().Count;

    /// <summary>
    /// The <paramref name="top"/> notes closest to <paramref name="query"/> (an embedding of the question).
    /// <paramref name="heroIds"/>, when given, first keeps only notes about those heroes: a metadata filter. It makes
    /// "Axe against Lion" find Axe's and Lion's notes rather than whichever hero's note happens to read most alike.
    /// Notes embedded with another model are skipped, since their vectors live in a different space.
    /// </summary>
    public IReadOnlyList<KnowledgeHit> Search(float[] query, string model, int top, IReadOnlyCollection<int>? heroIds = null)
    {
        var q = VectorMath.Normalize(query);
        return Load()
            .Where(e => e.Model == model && e.Vector.Length == q.Length)
            .Where(e => heroIds is null || heroIds.Count == 0 || (e.Chunk.HeroId is { } h && heroIds.Contains(h)))
            .Select(e => new KnowledgeHit(e.Chunk, VectorMath.Dot(q, e.Vector)))
            .OrderByDescending(hit => hit.Score)
            .Take(top)
            .ToList();
    }

    private List<(KnowledgeChunk Chunk, float[] Vector, string Model)> Load()
    {
        lock (_lock)
        {
            if (_cache is not null) return _cache;
            using var db = Open();
            using var cmd = Command(db, null, "SELECT id, source, hero_id, title, text, model, embedding FROM chunks");
            using var r = cmd.ExecuteReader();
            var list = new List<(KnowledgeChunk, float[], string)>();
            while (r.Read())
            {
                var chunk = new KnowledgeChunk(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2), r.GetString(3), r.GetString(4));
                list.Add((chunk, VectorMath.FromBytes((byte[])r.GetValue(6)), r.GetString(5)));
            }
            return _cache = list;
        }
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }

    private void Execute(string sql)
    {
        using var db = Open();
        using var cmd = Command(db, null, sql);
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }
}
