using System.Globalization;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace DocsRagMcp.Storage;

public sealed record ChunkToStore(int Ordinal, string? Location, string Text, ReadOnlyMemory<float> Embedding);

public sealed record SourceInfo(string Path, int ChunkCount, DateTimeOffset IndexedAt);

public sealed record SearchHit(string Path, string? Location, string Text, float Score);

/// <summary>
/// Stores document chunks and their embeddings in a single SQLite file. Search compares the query
/// vector with every chunk by cosine similarity (a linear scan is fast enough for tens of thousands
/// of chunks), and can also rank chunks by keywords with SQLite's built-in FTS5 full-text index.
/// </summary>
public sealed class ChunkStore
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;
        CREATE TABLE IF NOT EXISTS metadata (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS sources (
            path         TEXT PRIMARY KEY,
            content_hash TEXT NOT NULL,
            indexed_at   TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS chunks (
            id          INTEGER PRIMARY KEY,
            source_path TEXT NOT NULL,
            ordinal     INTEGER NOT NULL,
            location    TEXT,
            text        TEXT NOT NULL,
            embedding   BLOB NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_chunks_source_path ON chunks (source_path);

        -- Folders indexed with index_folder, which are watched and kept in sync.
        CREATE TABLE IF NOT EXISTS folders (
            path       TEXT PRIMARY KEY,
            indexed_at TEXT NOT NULL
        );

        -- Full-text index over the chunks table, kept in sync by the triggers below. The porter
        -- tokenizer matches word forms, so "deploy" also finds "deploying" and "deployment".
        CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(
            location, text, content = 'chunks', content_rowid = 'id', tokenize = 'porter unicode61');
        CREATE TRIGGER IF NOT EXISTS chunks_fts_insert AFTER INSERT ON chunks BEGIN
            INSERT INTO chunks_fts (rowid, location, text) VALUES (new.id, new.location, new.text);
        END;
        CREATE TRIGGER IF NOT EXISTS chunks_fts_delete AFTER DELETE ON chunks BEGIN
            INSERT INTO chunks_fts (chunks_fts, rowid, location, text) VALUES ('delete', old.id, old.location, old.text);
        END;
        CREATE TRIGGER IF NOT EXISTS chunks_fts_update AFTER UPDATE ON chunks BEGIN
            INSERT INTO chunks_fts (chunks_fts, rowid, location, text) VALUES ('delete', old.id, old.location, old.text);
            INSERT INTO chunks_fts (rowid, location, text) VALUES (new.id, new.location, new.text);
        END;
        """;

    private const string EmbeddingModelKey = "embedding_model";
    private const string KeywordIndexKey = "keyword_index";
    private const string KeywordIndexVersion = "1";

    // Share of the vector score in a hybrid score; the keyword score gets the rest. Keywords settle
    // close calls between passages with similar meaning, but never outvote a clearly better
    // meaning match. Chosen with samples/eval: lower values helped technical docs a little more but
    // started to push the right answer down on plain-language questions.
    private const double VectorWeight = 0.9;

    // How many of the best results from each ranking take part in the fusion.
    private const int MinCandidates = 50;

    // How many keyword matches, per candidate, are read before falling back to reading them all.
    private const int KeywordWindow = 4;

    // Keyword scores are divided by the best one, but never by less than this. SQLite gives a word
    // found in half of the passages or more a weight of 0.000001, so when only such words match, the
    // best match would otherwise be scaled up to a full keyword score. Matches on words found in
    // clearly fewer than half of the passages score far more than this, even among a few passages,
    // so they are scaled as before.
    private const double MinKeywordScale = 0.01;

    // A match in a heading (the chunk's location) counts twice as much as one in the body text.
    private const string Bm25 = "bm25(chunks_fts, 2.0, 1.0)";

    // Bumped in the same transaction as every change to the chunks, so a copy of the vectors kept in
    // memory can tell it is out of date, also when another server process changed the index file.
    private const string GenerationKey = "generation";
    private const string BumpGeneration = """
        INSERT INTO metadata (key, value) VALUES ('generation', '1')
        ON CONFLICT (key) DO UPDATE SET value = CAST(value AS INTEGER) + 1
        """;

    private readonly string _connectionString;
    private readonly bool _cacheVectors;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private VectorCache? _cache;

    /// <param name="databasePath">The SQLite file of the index.</param>
    /// <param name="cacheVectors">
    /// Whether searches keep every embedding in memory, so later searches don't read them from the
    /// file again. Results are the same either way; without the cache, each search is several times slower.
    /// </param>
    public ChunkStore(string databasePath, bool cacheVectors = true)
    {
        _cacheVectors = cacheVectors;
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = Schema;
            command.ExecuteNonQuery();
        }

        BuildKeywordIndexIfMissing(connection);
    }

    /// <summary>The embedding model the index was built with, or null if nothing was indexed yet.</summary>
    public async Task<string?> GetEmbeddingModelAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return (string?)await ScalarAsync(
            connection, "SELECT value FROM metadata WHERE key = $key", cancellationToken, ("$key", EmbeddingModelKey));
    }

    /// <summary>
    /// Makes sure the index is only ever used with one embedding model. An empty index adopts the
    /// configured model; an index that already holds vectors from another model is rejected.
    /// </summary>
    public async Task CheckEmbeddingModelAsync(string modelId, bool claimIfUnset, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var existing = (string?)await ScalarAsync(
            connection, "SELECT value FROM metadata WHERE key = $key", cancellationToken, ("$key", EmbeddingModelKey));

        if (existing == modelId)
        {
            return;
        }

        if (existing is not null)
        {
            var sourceCount = Convert.ToInt64(
                await ScalarAsync(connection, "SELECT COUNT(*) FROM sources", cancellationToken), CultureInfo.InvariantCulture);

            if (sourceCount > 0)
            {
                throw new InvalidOperationException(
                    $"This index was built with the embedding model '{existing}', but the server is configured for '{modelId}'. " +
                    $"Vectors from different models can't be compared: switch back to '{existing}', or set DOCSRAG_DATABASE to a new file.");
            }
        }

        if (claimIfUnset)
        {
            await ExecuteAsync(
                connection,
                "INSERT INTO metadata (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
                cancellationToken,
                ("$key", EmbeddingModelKey),
                ("$value", modelId));
        }
    }

    public async Task<string?> GetContentHashAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return (string?)await ScalarAsync(
            connection, "SELECT content_hash FROM sources WHERE path = $path", cancellationToken, ("$path", path));
    }

    /// <summary>Replaces everything stored for a file in one transaction.</summary>
    public async Task ReplaceSourceAsync(
        string path, string contentHash, IReadOnlyList<ChunkToStore> chunks, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteAsync(connection, "DELETE FROM chunks WHERE source_path = $path", cancellationToken, ("$path", path));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO sources (path, content_hash, indexed_at) VALUES ($path, $hash, $indexedAt)
            ON CONFLICT (path) DO UPDATE SET content_hash = excluded.content_hash, indexed_at = excluded.indexed_at
            """,
            cancellationToken,
            ("$path", path),
            ("$hash", contentHash),
            ("$indexedAt", Now()));

        await using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO chunks (source_path, ordinal, location, text, embedding)
            VALUES ($path, $ordinal, $location, $text, $embedding)
            """;
        insert.Parameters.AddWithValue("$path", path);
        var ordinal = insert.Parameters.Add("$ordinal", SqliteType.Integer);
        var location = insert.Parameters.Add("$location", SqliteType.Text);
        var text = insert.Parameters.Add("$text", SqliteType.Text);
        var embedding = insert.Parameters.Add("$embedding", SqliteType.Blob);

        foreach (var chunk in chunks)
        {
            ordinal.Value = chunk.Ordinal;
            location.Value = (object?)chunk.Location ?? DBNull.Value;
            text.Value = chunk.Text;
            embedding.Value = MemoryMarshal.AsBytes(chunk.Embedding.Span).ToArray();
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await ExecuteAsync(connection, BumpGeneration, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Removes a file, or every file inside a folder. Returns the paths that were removed.</summary>
    public async Task<IReadOnlyList<string>> RemoveAsync(string pathOrFolder, CancellationToken cancellationToken = default)
    {
        var removed = (await ListSourcePathsAsync(cancellationToken))
            .Where(path => PathUtils.IsSameOrUnder(path, pathOrFolder))
            .ToList();

        if (removed.Count == 0)
        {
            return removed;
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        foreach (var path in removed)
        {
            await ExecuteAsync(connection, "DELETE FROM chunks WHERE source_path = $path", cancellationToken, ("$path", path));
            await ExecuteAsync(connection, "DELETE FROM sources WHERE path = $path", cancellationToken, ("$path", path));
        }

        await ExecuteAsync(connection, BumpGeneration, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return removed;
    }

    /// <summary>Whether some passage contains every word of <paramref name="text"/>.</summary>
    public async Task<bool> ContainsWordsAsync(string text, CancellationToken cancellationToken = default)
    {
        var query = KeywordQuery.BuildAll(text);
        if (query is null)
        {
            return true;
        }

        await using var connection = await OpenAsync(cancellationToken);
        var found = await ScalarAsync(
            connection, "SELECT EXISTS (SELECT 1 FROM chunks_fts WHERE chunks_fts MATCH $query)", cancellationToken, ("$query", query));
        return found is long and not 0;
    }

    public Task<IReadOnlyList<string>> ListSourcePathsAsync(CancellationToken cancellationToken = default) =>
        ListPathsAsync("SELECT path FROM sources ORDER BY path", cancellationToken);

    /// <summary>Remembers a folder that was indexed, so it can be watched and kept in sync.</summary>
    public async Task AddFolderAsync(string folder, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO folders (path, indexed_at) VALUES ($path, $indexedAt)
            ON CONFLICT (path) DO UPDATE SET indexed_at = excluded.indexed_at
            """,
            cancellationToken,
            ("$path", folder),
            ("$indexedAt", Now()));
    }

    /// <summary>The folders that were indexed, sorted by path so a folder comes before its subfolders.</summary>
    public Task<IReadOnlyList<string>> ListFoldersAsync(CancellationToken cancellationToken = default) =>
        ListPathsAsync("SELECT path FROM folders ORDER BY path", cancellationToken);

    /// <summary>Forgets a folder and every indexed folder inside it. Returns the folders that were forgotten.</summary>
    public async Task<IReadOnlyList<string>> RemoveFoldersAsync(string pathOrFolder, CancellationToken cancellationToken = default)
    {
        var removed = (await ListFoldersAsync(cancellationToken))
            .Where(folder => PathUtils.IsSameOrUnder(folder, pathOrFolder))
            .ToList();

        await using var connection = await OpenAsync(cancellationToken);
        foreach (var folder in removed)
        {
            await ExecuteAsync(connection, "DELETE FROM folders WHERE path = $path", cancellationToken, ("$path", folder));
        }

        return removed;
    }

    public async Task<IReadOnlyList<SourceInfo>> ListSourcesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.path, COUNT(c.id), s.indexed_at
            FROM sources s LEFT JOIN chunks c ON c.source_path = s.path
            GROUP BY s.path, s.indexed_at
            ORDER BY s.path
            """;

        var sources = new List<SourceInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sources.Add(new SourceInfo(
                reader.GetString(0),
                reader.GetInt32(1),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        }

        return sources;
    }

    /// <summary>
    /// Returns the <paramref name="topK"/> most relevant chunks, best first, optionally only from the
    /// files that are, or are inside, one of the paths in <paramref name="within"/>. Without
    /// <paramref name="keywords"/>, chunks are ranked by cosine similarity to the query vector.
    /// With them, each candidate also gets a keyword score (BM25 over the full-text index), both
    /// scores are scaled to 0..1 and blended, so a passage that uses the exact terms of the question
    /// rises when its meaning is about as close as the others'. The returned score is always the
    /// cosine similarity, so it reads the same in both modes.
    /// <paramref name="limit"/> returns more results in the same order, for example for a reranker
    /// to choose from, without changing how the first <paramref name="topK"/> are ranked.
    /// </summary>
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        ReadOnlyMemory<float> query,
        int topK,
        IReadOnlyCollection<string>? within = null,
        string? keywords = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        var count = Math.Max(topK, limit ?? topK);

        await using var connection = await OpenAsync(cancellationToken);

        var similarities = await ScoreAllAsync(connection, query, within, cancellationToken);
        if (similarities.Count == 0)
        {
            return [];
        }

        var candidates = Math.Max(MinCandidates, topK * 5);
        var byVector = similarities
            .OrderByDescending(pair => pair.Value)
            .Take(candidates)
            .Select(pair => pair.Key)
            .ToList();

        var keywordQuery = keywords is null ? null : KeywordQuery.Build(keywords);
        var keywordScores = keywordQuery is null
            ? []
            : await ScoreByKeywordsAsync(connection, keywordQuery, similarities, candidates, cancellationToken);

        var ranked = keywordScores.Count == 0
            ? byVector.Take(count).ToList()
            : Blend(byVector, keywordScores, similarities).Take(count).ToList();

        // The candidate pool depends on topK only, so asking for more results never reorders the
        // first ones. If the pool is smaller than the limit, the next best by meaning fill it up.
        if (ranked.Count < count && ranked.Count < similarities.Count)
        {
            var taken = ranked.ToHashSet();
            ranked.AddRange(similarities
                .Where(pair => !taken.Contains(pair.Key))
                .OrderByDescending(pair => pair.Value)
                .Take(count - ranked.Count)
                .Select(pair => pair.Key));
        }

        var hits = await LoadHitsAsync(connection, ranked, similarities, cancellationToken);
        return ranked.Select(id => hits[id]).ToList();
    }

    /// <summary>
    /// Ranks the candidates from both lists by a weighted sum of their vector and keyword scores.
    /// Cosine similarities are scaled so the candidates span 0..1, and BM25 scores are divided by the
    /// best one, or by <see cref="MinKeywordScale"/> if the best one is lower; a candidate the keyword
    /// search didn't find gets a keyword score of 0.
    /// </summary>
    private static IEnumerable<long> Blend(
        List<long> byVector, Dictionary<long, double> keywordScores, Dictionary<long, float> similarities)
    {
        var candidates = byVector.Union(keywordScores.Keys).ToList();
        var lowest = candidates.Min(id => similarities[id]);
        var range = candidates.Max(id => similarities[id]) - lowest;
        var keywordScale = Math.Max(keywordScores.Values.Max(), MinKeywordScale);

        return candidates
            .Select(id =>
            {
                var vector = range > 0 ? (similarities[id] - lowest) / range : 1.0;
                var keyword = keywordScores.GetValueOrDefault(id) / keywordScale;
                return (Id: id, Score: (VectorWeight * vector) + ((1 - VectorWeight) * keyword));
            })
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => similarities[candidate.Id])
            .Select(candidate => candidate.Id);
    }

    /// <summary>
    /// Computes the cosine similarity of every chunk to the query. When <paramref name="within"/> is
    /// given, only chunks of files that are, or are inside, one of those paths take part, so the
    /// filter applies before ranking.
    /// </summary>
    private async Task<Dictionary<long, float>> ScoreAllAsync(
        SqliteConnection connection, ReadOnlyMemory<float> query, IReadOnlyCollection<string>? within, CancellationToken cancellationToken)
    {
        if (!_cacheVectors)
        {
            return await ScoreFromFileAsync(connection, query, within, cancellationToken);
        }

        var cache = await GetVectorCacheAsync(connection, cancellationToken);
        var similarities = new Dictionary<long, float>();
        for (var i = 0; i < cache.Count; i++)
        {
            if (cache.Lengths[i] != query.Length
                || (within is not null && !within.Any(scope => PathUtils.IsSameOrUnder(cache.Paths[i], scope))))
            {
                continue;
            }

            var score = TensorPrimitives.CosineSimilarity(query.Span, cache.Vector(i));
            if (!float.IsNaN(score))
            {
                similarities[cache.Ids[i]] = score;
            }
        }

        return similarities;
    }

    /// <summary>
    /// Reads the vectors into memory ahead of the first search, when searches keep them there.
    /// </summary>
    public async Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        if (!_cacheVectors)
        {
            return;
        }

        await using var connection = await OpenAsync(cancellationToken);
        await GetVectorCacheAsync(connection, cancellationToken);
    }

    /// <summary>
    /// Returns the copy of the vectors in memory, reading them again first if the index changed since
    /// they were read, here or in another process.
    /// </summary>
    private async Task<VectorCache> GetVectorCacheAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var generation = Convert.ToString(
            await ScalarAsync(connection, "SELECT value FROM metadata WHERE key = $key", cancellationToken, ("$key", GenerationKey)),
            CultureInfo.InvariantCulture) ?? "0";

        var cache = _cache;
        if (cache?.Generation == generation)
        {
            return cache;
        }

        await _cacheLock.WaitAsync(cancellationToken);
        try
        {
            // Another search may have loaded it while this one waited.
            if (_cache?.Generation != generation)
            {
                _cache = await VectorCache.LoadAsync(connection, generation, cancellationToken);
            }

            return _cache;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    /// <summary>The same as <see cref="ScoreAllAsync"/>, reading every embedding from the file.</summary>
    private static async Task<Dictionary<long, float>> ScoreFromFileAsync(
        SqliteConnection connection, ReadOnlyMemory<float> query, IReadOnlyCollection<string>? within, CancellationToken cancellationToken)
    {
        var similarities = new Dictionary<long, float>();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, source_path, embedding FROM chunks";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            if (within is not null && !within.Any(scope => PathUtils.IsSameOrUnder(reader.GetString(1), scope)))
            {
                continue;
            }

            var vector = MemoryMarshal.Cast<byte, float>(reader.GetFieldValue<byte[]>(2));
            if (vector.Length != query.Length)
            {
                continue;
            }

            var score = TensorPrimitives.CosineSimilarity(query.Span, vector);
            if (!float.IsNaN(score))
            {
                similarities[reader.GetInt64(0)] = score;
            }
        }

        return similarities;
    }

    /// <summary>
    /// Scores the best keyword matches with BM25 (higher is better). Only chunks that took part in
    /// the vector scan (same folder, same embedding size) are kept, so both scores cover the same chunks.
    /// </summary>
    /// <remarks>
    /// SQLite has to score every match either way, but with a LIMIT it keeps only the best rows instead
    /// of sorting all of them, which is about a third of the time when most passages match. Matches
    /// outside the searched folder are skipped after the query, so when the window runs out before
    /// enough of them are found, the query runs again without a limit. Ties are broken by rowid, so
    /// both queries return rows in the same order.
    /// </remarks>
    private static async Task<Dictionary<long, double>> ScoreByKeywordsAsync(
        SqliteConnection connection,
        string keywordQuery,
        Dictionary<long, float> eligible,
        int limit,
        CancellationToken cancellationToken)
    {
        var window = limit * KeywordWindow;
        var (scores, rows) = await ReadKeywordScoresAsync(connection, keywordQuery, eligible, limit, window, cancellationToken);
        if (scores.Count < limit && rows == window)
        {
            (scores, _) = await ReadKeywordScoresAsync(connection, keywordQuery, eligible, limit, window: null, cancellationToken);
        }

        return scores;
    }

    private static async Task<(Dictionary<long, double> Scores, int Rows)> ReadKeywordScoresAsync(
        SqliteConnection connection,
        string keywordQuery,
        Dictionary<long, float> eligible,
        int limit,
        int? window,
        CancellationToken cancellationToken)
    {
        var scores = new Dictionary<long, double>(limit);
        var rows = 0;

        // SQLite's bm25() returns lower values for better matches, so it is negated.
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT rowid, -{Bm25} FROM chunks_fts WHERE chunks_fts MATCH $query ORDER BY {Bm25}, rowid"
            + (window is null ? "" : " LIMIT $window");
        command.Parameters.AddWithValue("$query", keywordQuery);
        if (window is not null)
        {
            command.Parameters.AddWithValue("$window", window.Value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (scores.Count < limit && await reader.ReadAsync(cancellationToken))
        {
            rows++;
            var id = reader.GetInt64(0);
            if (eligible.ContainsKey(id))
            {
                scores[id] = reader.GetDouble(1);
            }
        }

        return (scores, rows);
    }

    private static async Task<Dictionary<long, SearchHit>> LoadHitsAsync(
        SqliteConnection connection, List<long> ids, Dictionary<long, float> similarities, CancellationToken cancellationToken)
    {
        var hits = new Dictionary<long, SearchHit>(ids.Count);

        await using var command = connection.CreateCommand();
        var names = ids.Select((_, i) => $"$id{i}").ToList();
        command.CommandText = $"SELECT id, source_path, location, text FROM chunks WHERE id IN ({string.Join(", ", names)})";
        for (var i = 0; i < ids.Count; i++)
        {
            command.Parameters.AddWithValue(names[i], ids[i]);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            hits[id] = new SearchHit(
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                similarities[id]);
        }

        return hits;
    }

    /// <summary>
    /// Indexes built before keyword search existed have chunks but an empty full-text index.
    /// Fill it once from the chunks table, so upgrading doesn't require re-indexing.
    /// </summary>
    private static void BuildKeywordIndexIfMissing(SqliteConnection connection)
    {
        using var check = connection.CreateCommand();
        check.CommandText = "SELECT value FROM metadata WHERE key = $key";
        check.Parameters.AddWithValue("$key", KeywordIndexKey);
        if (check.ExecuteScalar() as string == KeywordIndexVersion)
        {
            return;
        }

        using var transaction = connection.BeginTransaction();
        using (var rebuild = connection.CreateCommand())
        {
            rebuild.CommandText = """
                INSERT INTO chunks_fts (chunks_fts) VALUES ('rebuild');
                INSERT INTO metadata (key, value) VALUES ($key, $value)
                ON CONFLICT (key) DO UPDATE SET value = excluded.value;
                """;
            rebuild.Parameters.AddWithValue("$key", KeywordIndexKey);
            rebuild.Parameters.AddWithValue("$value", KeywordIndexVersion);
            rebuild.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<string>> ListPathsAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        var paths = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            paths.Add(reader.GetString(0));
        }

        return paths;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task<object?> ScalarAsync(
        SqliteConnection connection, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, sql, parameters);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is DBNull ? null : result;
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static SqliteCommand CreateCommand(SqliteConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
