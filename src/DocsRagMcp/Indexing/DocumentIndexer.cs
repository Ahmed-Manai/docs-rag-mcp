using System.Security.Cryptography;
using DocsRagMcp.Ingestion;
using DocsRagMcp.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace DocsRagMcp.Indexing;

public sealed record IndexReport(
    string Folder,
    int Added,
    int Updated,
    int Unchanged,
    int Removed,
    int Chunks,
    IReadOnlyList<string> Failed,
    IReadOnlyList<string> NoText);

public sealed record RemoveReport(IReadOnlyList<string> Files, IReadOnlyList<string> Folders);

/// <summary>What an index run would change, without reading, embedding or storing anything.</summary>
public sealed record DryRunReport(
    string Folder,
    int Added,
    int Updated,
    int Unchanged,
    int Removed,
    long BytesToRead,
    IReadOnlyList<string> FilesToRead,
    IReadOnlyList<string> Failed);

/// <summary>
/// Keeps the index in sync with a folder: new and changed files are read, chunked and embedded,
/// unchanged files are skipped by content hash, and deleted files are removed.
/// </summary>
public sealed class DocumentIndexer(
    ChunkStore store,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    TextChunker chunker,
    PathGuard pathGuard,
    DocsRagOptions options,
    ILogger<DocumentIndexer> logger)
{
    /// <summary>Larger files are not indexed, and not served as resources.</summary>
    public const long MaxFileBytes = 25 * 1024 * 1024;

    private const int EmbeddingBatchSize = 32;

    private static readonly HashSet<string> SkippedFolders =
        new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "packages", "__pycache__" };

    private static readonly EnumerationOptions ShallowEnumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    // One indexing run at a time: two runs over the same folder would race on the same files.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Raised after files were added to, updated in or removed from the index.</summary>
    public event Action? SourcesChanged;

    /// <summary>Indexes a folder and remembers it, so it can be watched and kept in sync.</summary>
    public async Task<IndexReport> IndexFolderAsync(string folder, CancellationToken cancellationToken = default) =>
        (await IndexAsync(folder, onlyIfRemembered: false, cancellationToken))!;

    /// <summary>
    /// Brings a remembered folder up to date. Returns null, without indexing anything, when the folder
    /// was removed from the index in the meantime, so a sync that was waiting for a removal to finish
    /// doesn't add the files back.
    /// </summary>
    public Task<IndexReport?> SyncFolderAsync(string folder, CancellationToken cancellationToken = default) =>
        IndexAsync(folder, onlyIfRemembered: true, cancellationToken);

    /// <summary>
    /// What <see cref="IndexFolderAsync"/> would do, without reading files into the index, embedding,
    /// storing or starting to watch: files are compared by content hash, and the report has the
    /// counts, the total size of the files that would be read, and up to 50 of them.
    /// </summary>
    public async Task<DryRunReport> DryRunFolderAsync(string folder, CancellationToken cancellationToken = default)
    {
        const int listLimit = 50;
        var root = pathGuard.ResolveFolder(folder);
        // A real run would stop here, so the dry run does too instead of reporting files as unchanged.
        await store.CheckEmbeddingModelAsync(options.EmbeddingModelId, claimIfUnset: false, cancellationToken);

        int added = 0, updated = 0, unchanged = 0;
        long bytes = 0;
        var toRead = new List<string>();
        var failed = new List<string>();
        var found = new HashSet<string>(PathUtils.Comparer);

        foreach (var file in EnumerateDocuments(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            found.Add(file);

            try
            {
                var hash = await HashFileAsync(file, cancellationToken);
                var previous = await store.GetContentHashAsync(file, cancellationToken);
                if (previous == hash)
                {
                    unchanged++;
                    continue;
                }

                if (previous is null) added++; else updated++;
                bytes += new FileInfo(file).Length;
                if (toRead.Count < listLimit) toRead.Add(file);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Skipping {File}", file);
                failed.Add($"{file}: {ex.Message}");
            }
        }

        var removed = (await store.ListSourcePathsAsync(cancellationToken))
            .Count(path => PathUtils.IsSameOrUnder(path, root) && !found.Contains(path));
        return new DryRunReport(root, added, updated, unchanged, removed, bytes, toRead, failed);
    }

    /// <summary>Removes a file, or a folder with every file inside it, from the index.</summary>
    public async Task<RemoveReport> RemoveAsync(string pathOrFolder, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var files = await store.RemoveAsync(pathOrFolder, cancellationToken);
            var folders = await store.RemoveFoldersAsync(pathOrFolder, cancellationToken);
            if (files.Count > 0)
            {
                SourcesChanged?.Invoke();
            }

            return new RemoveReport(files, folders);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Hidden folders, and folders such as node_modules and bin, are never indexed.</summary>
    public static bool IsSkippedFolder(string name) => name.StartsWith('.') || SkippedFolders.Contains(name);

    private async Task<IndexReport?> IndexAsync(string folder, bool onlyIfRemembered, CancellationToken cancellationToken)
    {
        var root = pathGuard.ResolveFolder(folder);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (onlyIfRemembered &&
                !(await store.ListFoldersAsync(cancellationToken)).Any(remembered => PathUtils.IsSameOrUnder(root, remembered)))
            {
                return null;
            }

            await store.CheckEmbeddingModelAsync(options.EmbeddingModelId, claimIfUnset: true, cancellationToken);

            int added = 0, updated = 0, unchanged = 0, chunkCount = 0;
            var failed = new List<string>();
            var noText = new List<string>();
            var found = new HashSet<string>(PathUtils.Comparer);

            // Files wait here until every chunk has its vector, so chunks of several small files
            // share one embedding request instead of each file sending its own.
            var waiting = new Queue<PendingFile>();
            var unembedded = new List<(PendingFile File, int Index)>();

            async Task StoreFinishedFilesAsync()
            {
                while (waiting.TryPeek(out var pending) && pending.Embedded == pending.Pieces.Count)
                {
                    waiting.Dequeue();
                    var chunks = pending.ToChunks();
                    await store.ReplaceSourceAsync(pending.File, pending.Hash, chunks, cancellationToken);

                    chunkCount += chunks.Count;
                    if (chunks.Count == 0)
                    {
                        // Nothing to search, usually a scanned PDF without a text layer or an empty file.
                        logger.LogWarning("No text found in {File}", pending.File);
                        noText.Add(pending.File);
                    }

                    if (pending.Previous is null)
                    {
                        added++;
                    }
                    else
                    {
                        updated++;
                    }

                    logger.LogInformation("Indexed {File} ({Chunks} chunks)", pending.File, chunks.Count);
                }
            }

            async Task EmbedAsync(bool all)
            {
                while (unembedded.Count >= EmbeddingBatchSize || (all && unembedded.Count > 0))
                {
                    var batch = unembedded.Take(EmbeddingBatchSize).ToList();
                    unembedded.RemoveRange(0, batch.Count);
                    var inputs = batch.Select(item => item.File.ContextualText(item.Index));
                    var embeddings = await embeddingGenerator.GenerateAsync(inputs, cancellationToken: cancellationToken);

                    if (embeddings.Count != batch.Count)
                    {
                        throw new InvalidOperationException(
                            $"The embedding service returned {embeddings.Count} vectors for {batch.Count} chunks.");
                    }

                    for (var i = 0; i < batch.Count; i++)
                    {
                        batch[i].File.SetVector(batch[i].Index, embeddings[i].Vector);
                    }

                    await StoreFinishedFilesAsync();
                }

                await StoreFinishedFilesAsync();
            }

            foreach (var file in EnumerateDocuments(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                found.Add(file);

                PendingFile pending;
                try
                {
                    var hash = await HashFileAsync(file, cancellationToken);
                    var previous = await store.GetContentHashAsync(file, cancellationToken);
                    if (previous == hash)
                    {
                        unchanged++;
                        continue;
                    }

                    pending = new PendingFile(file, hash, previous, ReadAndChunk(file));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A broken or locked file shouldn't stop the rest of the folder from being indexed.
                    logger.LogWarning(ex, "Skipping {File}", file);
                    failed.Add($"{file}: {ex.Message}");
                    continue;
                }

                waiting.Enqueue(pending);
                unembedded.AddRange(Enumerable.Range(0, pending.Pieces.Count).Select(index => (pending, index)));
                await EmbedAsync(all: false);
            }

            await EmbedAsync(all: true);

            var deleted = (await store.ListSourcePathsAsync(cancellationToken))
                .Where(path => PathUtils.IsSameOrUnder(path, root) && !found.Contains(path))
                .ToList();

            foreach (var path in deleted)
            {
                await store.RemoveAsync(path, cancellationToken);
            }

            await store.AddFolderAsync(root, cancellationToken);
            if (added + updated + deleted.Count > 0)
            {
                SourcesChanged?.Invoke();
            }

            return new IndexReport(root, added, updated, unchanged, deleted.Count, chunkCount, failed, noText);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The text that gets embedded: the chunk prefixed with its file name and section (for a PDF
    /// page, its page number), so a passage like "Run the installer" still matches a query about
    /// "setup on Windows".
    /// </summary>
    public static string ContextualText(string fileName, string? location, string text) =>
        location is null ? $"{fileName}\n\n{text}" : $"{fileName} > {location}\n\n{text}";

    private IReadOnlyList<(string? Location, string? EmbeddedLocation, string Text)> ReadAndChunk(string file) =>
        DocumentReader.Read(file)
            .SelectMany(part => (part.RepeatedHeader is { } header
                    ? chunker.SplitRows(part.Text, header)
                    : chunker.Split(part.Text))
                .Select(text => (part.Location, part.EmbeddedLocation ?? part.Location, text)))
            .ToList();

    /// <summary>A new or changed file whose chunks are waiting for their vectors.</summary>
    private sealed class PendingFile(string file, string hash, string? previous, IReadOnlyList<(string? Location, string? EmbeddedLocation, string Text)> pieces)
    {
        private readonly string _fileName = Path.GetFileName(file);
        private readonly ReadOnlyMemory<float>[] _vectors = new ReadOnlyMemory<float>[pieces.Count];

        public string File => file;

        public string Hash => hash;

        public string? Previous => previous;

        public IReadOnlyList<(string? Location, string? EmbeddedLocation, string Text)> Pieces => pieces;

        public int Embedded { get; private set; }

        public string ContextualText(int index) => DocumentIndexer.ContextualText(_fileName, pieces[index].EmbeddedLocation, pieces[index].Text);

        public void SetVector(int index, ReadOnlyMemory<float> vector)
        {
            _vectors[index] = vector;
            Embedded++;
        }

        public IReadOnlyList<ChunkToStore> ToChunks() =>
            pieces.Select((piece, index) => new ChunkToStore(index, piece.Location, piece.Text, _vectors[index])).ToList();
    }

    private static IEnumerable<string> EnumerateDocuments(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var folder = pending.Pop();

            foreach (var subfolder in Directory.EnumerateDirectories(folder, "*", ShallowEnumeration).Order(StringComparer.Ordinal).Reverse())
            {
                if (!IsSkippedFolder(Path.GetFileName(subfolder)))
                {
                    pending.Push(subfolder);
                }
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*", ShallowEnumeration).Order(StringComparer.Ordinal))
            {
                if (DocumentReader.IsSupported(file) && new FileInfo(file).Length <= MaxFileBytes)
                {
                    yield return file;
                }
            }
        }
    }

    /// <summary>
    /// The file's SHA-256, followed by the version of its format's reader once that reader has
    /// changed, so a file indexed with an older reader no longer matches and is read again. Files
    /// whose reader never changed keep the plain hash, so upgrading doesn't embed them again.
    /// </summary>
    private static async Task<string> HashFileAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        var readerVersion = DocumentReader.ReaderVersion(file);
        return readerVersion == 1 ? hash : $"{hash}:reader{readerVersion}";
    }
}
