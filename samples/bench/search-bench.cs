#:project ../../src/DocsRagMcp/DocsRagMcp.csproj

// Measures how search time grows with the size of the index, to decide whether docs-rag-mcp needs a
// vector index and what kind. Builds indexes of random unit vectors (search time doesn't depend on
// what the vectors mean), then times, per size:
//
// - search:            ChunkStore.SearchAsync as search_docs calls it, by meaning only
// - hybrid search:     the same with keywords, as search_docs calls it by default
// - read only:         reading every embedding from SQLite, without comparing anything
// - in-memory scan:    cosine similarity over vectors already loaded into one array, plus top 20
//
// "read only" against "search" shows how much of a search is reading rows rather than math, and
// "in-memory scan" is the time a search could take if the vectors stayed in memory between searches.
//
//   dotnet run samples/bench/search-bench.cs -- 10000 50000 100000
//
// Optional: --dim 768 (nomic-embed-text; text-embedding-3-small is 1536), --queries 20.

using System.Diagnostics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using DocsRagMcp.Storage;
using Microsoft.Data.Sqlite;

var sizes = new List<int>();
var dim = 768;
var queries = 20;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--dim": dim = int.Parse(args[++i]); break;
        case "--queries": queries = int.Parse(args[++i]); break;
        default: sizes.Add(int.Parse(args[i])); break;
    }
}

if (sizes.Count == 0)
{
    sizes.AddRange([10_000, 50_000, 100_000]);
}

const int ChunksPerFile = 20;
string[] words = ["hotel", "budget", "travel", "expense", "remote", "laptop", "contract", "holiday", "meeting", "office",
    "invoice", "client", "deadline", "security", "password", "backup", "release", "server", "network", "printer"];

var random = new Random(42);
float[] RandomUnitVector()
{
    var vector = new float[dim];
    for (var j = 0; j < dim; j++)
    {
        vector[j] = (float)((random.NextDouble() * 2) - 1);
    }

    TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
    return vector;
}

string RandomText() => string.Join(' ', Enumerable.Range(0, 60).Select(_ => words[random.Next(words.Length)]));

static double Median(List<double> values)
{
    values.Sort();
    return values[values.Count / 2];
}

static double P95(List<double> values)
{
    values.Sort();
    return values[Math.Min(values.Count - 1, (int)Math.Ceiling(values.Count * 0.95) - 1)];
}

Console.WriteLine($"{RuntimeInformation.OSDescription}, {Environment.ProcessorCount} cores, {RuntimeInformation.FrameworkDescription}");
Console.WriteLine($"{dim} dimensions, {queries} queries per measurement, times in milliseconds (median / p95)");
Console.WriteLine();
Console.WriteLine("| Chunks | Index file | Search | Hybrid search | Read only | In-memory scan | Vectors in memory |");
Console.WriteLine("|---:|---:|---:|---:|---:|---:|---:|");

foreach (var size in sizes)
{
    var database = Path.Combine(Path.GetTempPath(), $"docs-rag-bench-{Guid.NewGuid():N}.db");
    try
    {
        var store = new ChunkStore(database);
        for (var file = 0; file * ChunksPerFile < size; file++)
        {
            var chunks = Enumerable.Range(0, Math.Min(ChunksPerFile, size - (file * ChunksPerFile)))
                .Select(ordinal => new ChunkToStore(ordinal, $"Section {ordinal}", RandomText(), RandomUnitVector()))
                .ToList();
            await store.ReplaceSourceAsync($"/bench/file{file:D6}.md", $"hash{file}", chunks);
        }

        var queryVectors = Enumerable.Range(0, queries).Select(_ => RandomUnitVector()).ToList();
        var queryWords = Enumerable.Range(0, queries).Select(_ => $"{words[random.Next(words.Length)]} {words[random.Next(words.Length)]}").ToList();

        async Task<List<double>> TimeAsync(Func<int, Task> run)
        {
            await run(0); // warm-up: page cache, JIT, connection pool
            var times = new List<double>();
            for (var q = 0; q < queries; q++)
            {
                var stopwatch = Stopwatch.StartNew();
                await run(q);
                times.Add(stopwatch.Elapsed.TotalMilliseconds);
            }

            return times;
        }

        var search = await TimeAsync(q => store.SearchAsync(queryVectors[q], topK: 5, limit: 20));
        var hybrid = await TimeAsync(q => store.SearchAsync(queryVectors[q], topK: 5, keywords: queryWords[q], limit: 20));

        var readOnly = await TimeAsync(async _ =>
        {
            await using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, source_path, embedding FROM chunks";
            await using var reader = await command.ExecuteReaderAsync();
            long total = 0;
            while (await reader.ReadAsync())
            {
                total += reader.GetFieldValue<byte[]>(2).Length;
            }

            GC.KeepAlive(total);
        });

        // Load every vector once, as an in-memory cache would.
        var matrix = new float[(long)size * dim];
        await using (var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT embedding FROM chunks ORDER BY id";
            await using var reader = await command.ExecuteReaderAsync();
            var row = 0;
            while (await reader.ReadAsync())
            {
                MemoryMarshal.Cast<byte, float>(reader.GetFieldValue<byte[]>(0)).CopyTo(matrix.AsSpan(row++ * dim, dim));
            }
        }

        var scores = new float[size];
        var inMemory = await TimeAsync(q =>
        {
            var query = queryVectors[q];
            for (var row = 0; row < size; row++)
            {
                // The stored vectors are unit length, so the dot product is the cosine similarity.
                scores[row] = TensorPrimitives.Dot(query, matrix.AsSpan(row * dim, dim));
            }

            var best = new PriorityQueue<int, float>();
            for (var row = 0; row < size; row++)
            {
                best.Enqueue(row, scores[row]);
                if (best.Count > 20)
                {
                    best.Dequeue();
                }
            }

            return Task.CompletedTask;
        });

        var fileMb = new FileInfo(database).Length / 1024.0 / 1024.0;
        var memoryMb = (double)matrix.Length * sizeof(float) / 1024 / 1024;
        Console.WriteLine(
            $"| {size:N0} | {fileMb:N0} MB | {Median(search):N0} / {P95(search):N0} | {Median(hybrid):N0} / {P95(hybrid):N0} " +
            $"| {Median(readOnly):N0} / {P95(readOnly):N0} | {Median(inMemory):N1} / {P95(inMemory):N1} | {memoryMb:N0} MB |");
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { database, database + "-wal", database + "-shm" })
        {
            File.Delete(file);
        }
    }
}
