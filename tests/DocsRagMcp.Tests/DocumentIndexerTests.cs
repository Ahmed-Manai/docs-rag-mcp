using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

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

    [Theory]
    [InlineData("paper.pdf", 2)]
    [InlineData("PAPER.PDF", 2)]
    [InlineData("guide.md", 1)]
    [InlineData("notes.rtf", 1)]
    public void Reader_versions_start_at_1(string file, int version) =>
        Assert.Equal(version, DocsRagMcp.Ingestion.DocumentReader.ReaderVersion(file));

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
