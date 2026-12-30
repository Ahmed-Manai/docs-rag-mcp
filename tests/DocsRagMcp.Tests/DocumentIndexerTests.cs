using System.Security.Cryptography;
using DocsRagMcp.Indexing;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Writer;

namespace DocsRagMcp.Tests;

public sealed class DocumentIndexerTests : IDisposable
{
    private readonly TestServer _server = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task Indexes_supported_files_and_skips_everything_else()
    {
        var guide = _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        var todo = _server.Docs.Write("notes/todo.txt", "Buy milk.");
        _server.Docs.Write("Program.cs", "class Program {}");
        _server.Docs.Write("node_modules/package/readme.md", "Not my docs.");
        _server.Docs.Write(".git/description.md", "Not my docs either.");

        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal(2, report.Added);
        Assert.Empty(report.Failed);
        Assert.Empty(report.NoText);
        Assert.Equal([guide, todo], await _server.Store.ListSourcePathsAsync());
    }

    [Fact]
    public async Task Oversized_files_are_reported_without_reading_or_indexing_them()
    {
        var guide = _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        var large = _server.Docs.Combine("manual.txt");
        using (var file = File.Create(large))
        {
            file.SetLength(DocumentIndexer.MaxFileBytes + 1);
        }

        var dryRun = await _server.Indexer.DryRunFolderAsync(_server.Docs.Path);
        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal([guide], dryRun.FilesToRead);
        Assert.Equal(new FileInfo(guide).Length, dryRun.BytesToRead);
        Assert.Equal([large], dryRun.TooLarge);
        Assert.Equal([large], report.TooLarge);
        Assert.Empty(report.Failed);
        Assert.Equal(1, report.Added);
        Assert.Equal([guide], await _server.Store.ListSourcePathsAsync());
    }

    [Fact]
    public async Task A_file_that_grows_past_the_limit_is_both_removed_and_reported()
    {
        var path = _server.Docs.Write("notes.txt", "Small enough to index.");
        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);
        using (var file = File.OpenWrite(path))
        {
            file.SetLength(DocumentIndexer.MaxFileBytes + 1);
        }

        var dryRun = await _server.Indexer.DryRunFolderAsync(_server.Docs.Path);
        Assert.Equal(1, dryRun.Removed);
        Assert.Equal([path], dryRun.TooLarge);
        Assert.Equal([path], await _server.Store.ListSourcePathsAsync());

        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);
        Assert.Equal(1, report.Removed);
        Assert.Equal([path], report.TooLarge);
        Assert.Empty(await _server.Store.ListSourcePathsAsync());
    }

    [Fact]
    public async Task Unchanged_files_are_not_embedded_again()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);
        var callsAfterFirstRun = _server.Embeddings.Calls;

        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal(1, report.Unchanged);
        Assert.Equal(0, report.Added + report.Updated);
        Assert.Equal(callsAfterFirstRun, _server.Embeddings.Calls);
    }

    [Fact]
    public async Task Changed_and_deleted_files_are_picked_up()
    {
        var guide = _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        var old = _server.Docs.Write("old.md", "Outdated page.");
        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        File.WriteAllText(guide, "# Setup\nInstall the app with winget.");
        File.Delete(old);
        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal(1, report.Updated);
        Assert.Equal(1, report.Removed);
        Assert.Equal([guide], await _server.Store.ListSourcePathsAsync());
    }

    [Fact]
    public async Task Unreadable_file_is_reported_and_the_rest_is_still_indexed()
    {
        _server.Docs.Write("broken.pdf", "this is not a real PDF");
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");

        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal(1, report.Added);
        Assert.Contains("broken.pdf", Assert.Single(report.Failed));
    }

    [Fact]
    public async Task Embedded_text_starts_with_the_file_name_and_section()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");

        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.StartsWith("guide.md > Setup\n\n", Assert.Single(_server.Embeddings.Inputs));
    }

    [Fact]
    public async Task Pdf_pages_keep_their_section_name_but_embed_only_their_page_number()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText("Rotate the keys every month.", 12, new PdfPoint(25, 700), font);
        builder.Bookmarks = new Bookmarks([
            new DocumentBookmarkNode("Key rotation", 0, new ExplicitDestination(1, ExplicitDestinationType.FitPage,
                ExplicitDestinationCoordinates.Empty), []),
        ]);
        File.WriteAllBytes(_server.Docs.Combine("policy.pdf"), builder.Build());

        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal("Key rotation (page 1)", Assert.Single(ReadChunks()).Location);
        Assert.Equal("policy.pdf > page 1\n\nRotate the keys every month.", Assert.Single(_server.Embeddings.Inputs));
    }

    [Fact]
    public async Task Every_chunk_of_a_long_sheet_starts_with_its_column_names()
    {
        Workbook.Write(_server.Docs.Combine("prices.xlsx"), "Prices",
            [["Plan", "Region", "Price per seat"], .. Enumerable.Range(1, 200).Select(i => new[] { $"Plan {i}", $"Region {i}", $"{i}" })]);

        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.True(_server.Embeddings.Inputs.Count > 1);
        Assert.All(_server.Embeddings.Inputs, input =>
            Assert.StartsWith("prices.xlsx > Sheet: Prices\n\nPlan | Region | Price per seat\n", input));
    }

    [Fact]
    public async Task Every_chunk_of_a_long_csv_starts_with_its_column_names()
    {
        File.WriteAllLines(_server.Docs.Combine("prices.csv"),
            ["Plan,Region,Price per seat", .. Enumerable.Range(1, 200).Select(i => $"Plan {i},Region {i},{i}")]);

        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.True(_server.Embeddings.Inputs.Count > 1);
        Assert.All(_server.Embeddings.Inputs, input =>
            Assert.StartsWith("prices.csv\n\nPlan | Region | Price per seat\n", input));
    }

    [Fact]
    public async Task Files_indexed_with_an_older_reader_are_read_again_once()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        var pdf = _server.Docs.Combine("travel-policy.pdf");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "travel-policy.pdf"), pdf);
        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        // An index built before the PDF reader changed stored the plain hash.
        SetStoredHash(pdf, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pdf))));
        var callsBefore = _server.Embeddings.Calls;

        var dryRun = await _server.Indexer.DryRunFolderAsync(_server.Docs.Path);
        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);
        var again = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal((0, 1, 1), (dryRun.Added, dryRun.Updated, dryRun.Unchanged));
        Assert.Equal((0, 1, 1), (report.Added, report.Updated, report.Unchanged));
        Assert.True(_server.Embeddings.Calls > callsBefore);
        Assert.Equal((0, 0, 2), (again.Added, again.Updated, again.Unchanged));
    }

    [Fact]
    public async Task Older_latex_index_is_refreshed_with_clean_passages_once()
    {
        var path = _server.Docs.Write("paper.tex", """
            \section{Architecture}
            A \emph{small} model similar to \citep{internal-paper-key}.
            Math $\sqrt{d_k}$.
            """);
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        // Simulate a hash stored before the LaTeX reader changed.
        SetStoredHash(path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));

        var dryRun = await _server.Indexer.DryRunFolderAsync(_server.Docs.Path);
        var countBefore = _server.Embeddings.Inputs.Count;
        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);
        var again = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal((0, 1, 1), (dryRun.Added, dryRun.Updated, dryRun.Unchanged));
        Assert.Equal((0, 1, 1), (report.Added, report.Updated, report.Unchanged));
        Assert.Equal((0, 0, 2), (again.Added, again.Updated, again.Unchanged));
        var input = Assert.Single(_server.Embeddings.Inputs.Skip(countBefore));
        Assert.Contains("A small model similar to.", input);
        Assert.Contains("Math $\\sqrt{d_k}$.", input);
        Assert.DoesNotContain("internal-paper-key", input);
    }

    [Theory]
    [InlineData("paper.pdf", 7)]
    [InlineData("PAPER.PDF", 7)]
    [InlineData("guide.md", 2)]
    [InlineData("GUIDE.MARKDOWN", 2)]
    [InlineData("guide.mdx", 2)]
    [InlineData("guide.ipynb", 2)]
    [InlineData("notes.rtf", 1)]
    [InlineData("paper.tex", 2)]
    [InlineData("PAPER.TEX", 2)]
    [InlineData("report.docx", 2)]
    [InlineData("report.odt", 2)]
    [InlineData("deck.odp", 2)]
    [InlineData("deck.pptx", 3)]
    [InlineData("DECK.PPTX", 3)]
    public void Reader_versions_start_at_1(string file, int version) =>
        Assert.Equal(version, DocsRagMcp.Ingestion.DocumentReader.ReaderVersion(file));

    [Fact]
    public async Task Chunks_of_small_files_share_embedding_requests()
    {
        for (var i = 1; i <= 10; i++)
        {
            _server.Docs.Write($"note{i}.md", $"# Note {i}\nRemember item {i}.");
        }

        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        Assert.Equal(10, report.Added);
        Assert.Equal(10, report.Chunks);
        Assert.Equal(1, _server.Embeddings.Calls);
    }

    [Fact]
    public async Task Each_chunk_keeps_its_own_vector_when_files_share_requests()
    {
        // The sheet has more chunks than one request holds, and the notes around it have one each.
        _server.Docs.Write("a.md", "# Alpha\nThe first note.");
        File.WriteAllLines(_server.Docs.Combine("b.csv"), ["Plan,Price", .. Enumerable.Range(1, 2000).Select(i => $"Plan {i},{i}")]);
        _server.Docs.Write("c.md", "# Gamma\nThe last note.");

        var report = await _server.Indexer.IndexFolderAsync(_server.Docs.Path);

        var chunks = ReadChunks();
        Assert.Equal(3, report.Added);
        Assert.True(chunks.Count > 40);
        Assert.Equal(chunks.Count, _server.Embeddings.Inputs.Count);
        Assert.Equal((chunks.Count + 31) / 32, _server.Embeddings.Calls);
        foreach (var group in chunks.GroupBy(chunk => chunk.Path))
        {
            Assert.Equal(Enumerable.Range(0, group.Count()), group.Select(chunk => chunk.Ordinal).Order());
        }

        Assert.All(chunks, chunk => Assert.Equal(
            FakeEmbeddingGenerator.Embed(DocumentIndexer.ContextualText(Path.GetFileName(chunk.Path), chunk.Location, chunk.Text)),
            chunk.Embedding));
    }

    private List<(string Path, int Ordinal, string? Location, string Text, float[] Embedding)> ReadChunks()
    {
        var chunks = new List<(string, int, string?, string, float[])>();
        using (var connection = new SqliteConnection($"Data Source={_server.Options.DatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT source_path, ordinal, location, text, embedding FROM chunks";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                chunks.Add((
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>((byte[])reader[4]).ToArray()));
            }
        }

        SqliteConnection.ClearAllPools();
        return chunks;
    }

    private void SetStoredHash(string path, string hash)
    {
        using (var connection = new SqliteConnection($"Data Source={_server.Options.DatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE sources SET content_hash = $hash WHERE path = $path";
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$path", path);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        SqliteConnection.ClearAllPools();
    }
}
