#:project ../../src/DocsRagMcp/DocsRagMcp.csproj
#:property PublishAot=false

// Times a first index of a folder with Ollama, and counts the embedding requests it sends.
//
//   dotnet run samples/bench/index-bench.cs -- <folder>
//
// Uses DOCSRAG_MODEL (default nomic-embed-text) on http://localhost:11434, and a new index file
// that is deleted afterwards.

using System.Diagnostics;
using DocsRagMcp;
using DocsRagMcp.Indexing;
using DocsRagMcp.Ingestion;
using DocsRagMcp.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OllamaSharp;

var folder = Path.GetFullPath(args[0]);
var model = Environment.GetEnvironmentVariable("DOCSRAG_MODEL") ?? "nomic-embed-text";
var database = Path.Combine(Path.GetTempPath(), $"index-bench-{Guid.NewGuid():N}.db");
var options = new DocsRagOptions { Provider = EmbeddingProvider.Ollama, Model = model, DatabasePath = database };
var embeddings = new CountingGenerator(new OllamaApiClient(new Uri("http://localhost:11434"), model));
var indexer = new DocumentIndexer(
    new ChunkStore(database),
    embeddings,
    new TextChunker(options.ChunkSize, options.ChunkOverlap),
    new PathGuard([]),
    options,
    NullLogger<DocumentIndexer>.Instance);

var watch = Stopwatch.StartNew();
var report = await indexer.IndexFolderAsync(folder);
watch.Stop();
Console.WriteLine($"{report.Added} files, {report.Chunks} passages, {embeddings.Requests} requests, {watch.Elapsed.TotalSeconds:F1} s");

Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
File.Delete(database);

sealed class CountingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public int Requests { get; private set; }

    public override Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        Requests++;
        return base.GenerateAsync(values, options, cancellationToken);
    }
}
