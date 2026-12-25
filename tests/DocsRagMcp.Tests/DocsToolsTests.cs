using DocsRagMcp.Resources;
using DocsRagMcp.Storage;
using ModelContextProtocol;

namespace DocsRagMcp.Tests;

public sealed class DocsToolsTests : IDisposable
{
    private readonly TestServer _server = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task Search_finds_the_relevant_passage_and_cites_its_file_and_section()
    {
        _server.Docs.Write(
            "billing.md",
            "# Refunds\nRefunds are paid back within five business days.\n\n# Invoices\nInvoices are sent on the first of each month.");
        _server.Docs.Write("travel.md", "# Hotels\nBook hotels through the travel portal.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        var result = await _server.Tools.SearchDocsAsync("how many days until refunds are paid", topK: 1);

        Assert.Contains($"{_server.Docs.Combine("billing.md")} > Refunds", result);
        Assert.Contains("five business days", result);
    }

    [Fact]
    public async Task Search_reranks_the_best_candidates_and_keeps_the_cosine_score()
    {
        // The fake model only trusts passages that mention a deadline, which the plain search ranks lower.
        var reranking = new FakeRerankClient
        {
            Score = (_, documents) => documents.Select(d => (double?)(d.Contains("deadline", StringComparison.Ordinal) ? 1 : 0)).ToList(),
        };
        using var server = new TestServer(rerankClient: reranking, rerankCandidates: 3);
        server.Docs.Write("refunds.md", "# Refunds\nRefunds are paid back to the card.\n\n# Refund deadline\nAsk for refunds within 30 days.");
        server.Docs.Write("travel.md", "# Hotels\nBook hotels through the travel portal.");
        await server.Tools.IndexFolderAsync(server.Docs.Path);
        await _server.Tools.IndexFolderAsync(server.Docs.Path);

        var plain = await _server.Tools.SearchDocsAsync("refunds are paid back", topK: 2);
        var reranked = await server.Tools.SearchDocsAsync("refunds are paid back", topK: 1);

        Assert.Contains("refunds.md > Refunds (score", plain.Split("\n\n")[1]);
        Assert.Contains("refunds.md > Refund deadline (score", reranked);
        Assert.Equal(Score(plain, "Refund deadline"), Score(reranked, "Refund deadline"));
        Assert.Equal(3, Assert.Single(reranking.Calls).Documents.Count);
    }

    [Fact]
    public async Task Search_keeps_its_order_when_the_reranker_fails()
    {
        var reranking = new FakeRerankClient { Score = (_, _) => throw new HttpRequestException("Connection refused") };
        using var server = new TestServer(rerankClient: reranking);
        server.Docs.Write("refunds.md", "# Refunds\nRefunds are paid back to the card.\n\n# Refund deadline\nAsk for refunds within 30 days.");
        await server.Tools.IndexFolderAsync(server.Docs.Path);
        await _server.Tools.IndexFolderAsync(server.Docs.Path);

        var result = await server.Tools.SearchDocsAsync("refunds are paid back", topK: 2);

        Assert.Equal(await _server.Tools.SearchDocsAsync("refunds are paid back", topK: 2), result);
        Assert.Contains("Connection refused", Assert.Single(server.Logger.Entries).Message);
    }

    private static string Score(string result, string section) =>
        result.Split('\n').Single(line => line.Contains($"> {section} (score", StringComparison.Ordinal)).Split("(score ")[1];

    [Theory]
    [InlineData("absolute")]
    [InlineData("relative")]
    [InlineData("uri")]
    [InlineData("file")]
    public async Task Search_can_be_limited_to_part_of_the_index(string form)
    {
        _server.Docs.Write("api/v1/auth.md", "# Tokens\nTokens expire after one hour.");
        var v2 = _server.Docs.Write("api/v2/auth.md", "# Tokens\nTokens expire after one day.");
        _server.Docs.Write("guides/auth.md", "# Tokens\nTokens expire when you sign out.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        var folder = form switch
        {
            "absolute" => _server.Docs.Combine("api", "v2"),
            "relative" => "api/v2",
            "uri" => DocsResources.ToUri(_server.Docs.Combine("api", "v2")),
            _ => v2,
        };

        var result = await _server.Tools.SearchDocsAsync("when do tokens expire", topK: 5, folder: folder);

        Assert.StartsWith("1 passages", result);
        Assert.Contains($"{v2} > Tokens", result);
    }

    [Fact]
    public async Task Search_in_a_folder_with_no_indexed_files_says_so()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);
        var calls = _server.Embeddings.Calls;

        var result = await _server.Tools.SearchDocsAsync("install", folder: "no-such-folder");

        Assert.Equal("No indexed files are inside no-such-folder. Use list_sources to see the indexed files.", result);
        Assert.Equal(calls, _server.Embeddings.Calls);
    }

    [Fact]
    public async Task Dry_run_reports_a_new_file_without_embedding_or_indexing_it()
    {
        var file = _server.Docs.Write("notes.md", "# Notes\nNothing to see.");
        var calls = _server.Embeddings.Calls;

        var result = await _server.Tools.IndexFolderAsync(_server.Docs.Path, dryRun: true);

        Assert.Contains("1 would be added, 0 updated, 0 unchanged, 0 removed", result);
        Assert.Contains(file, result);
        Assert.Equal(calls, _server.Embeddings.Calls);
        Assert.Contains("The index is empty", await _server.Tools.ListSourcesAsync());
    }

    [Fact]
    public async Task Dry_run_after_indexing_reports_unchanged_files_and_removals()
    {
        var kept = _server.Docs.Write("kept.md", "# Kept\nStill here.");
        var changed = _server.Docs.Write("changed.md", "# Changed\nOld text.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);
        _server.Docs.Write("changed.md", "# Changed\nNew text.");
        File.Delete(_server.Docs.Combine("changed.md"));

        var result = await _server.Tools.IndexFolderAsync(_server.Docs.Path, dryRun: true);

        Assert.Contains("0 would be added, 0 updated, 1 unchanged, 1 removed", result);
        Assert.DoesNotContain(kept, result);
        Assert.DoesNotContain(changed, result);
    }

    [Fact]
    public async Task Search_on_an_empty_index_explains_what_to_do()
    {
        var result = await _server.Tools.SearchDocsAsync("anything");

        Assert.Contains("index_folder", result);
    }

    [Theory]
    [InlineData("absolute")]
    [InlineData("relative")]
    [InlineData("uri")]
    public async Task List_sources_can_be_limited_to_part_of_the_index(string form)
    {
        _server.Docs.Write("api/v1/auth.md", "# Tokens\nOne hour.");
        var v2 = _server.Docs.Write("api/v2/auth.md", "# Tokens\nOne day.");
        _server.Docs.Write("guides/auth.md", "# Tokens\nUntil sign-out.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        var folder = form switch
        {
            "absolute" => _server.Docs.Combine("api", "v2"),
            "relative" => "api/v2",
            _ => DocsResources.ToUri(_server.Docs.Combine("api", "v2")),
        };

        var result = await _server.Tools.ListSourcesAsync(folder: folder);

        Assert.Contains($"1 indexed files in {folder}", result);
        Assert.Contains(v2, result);
        Assert.DoesNotContain("api/v1/auth.md", result);
        Assert.DoesNotContain("guides", result);
    }

    [Fact]
    public async Task List_sources_in_a_folder_with_no_indexed_files_says_so()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        var result = await _server.Tools.ListSourcesAsync(folder: "no-such-folder");

        Assert.Contains("No indexed files are inside no-such-folder.", result);
    }

    [Fact]
    public async Task Indexing_outside_the_allowed_paths_returns_a_clear_error()
    {
        using var server = new TestServer(allowedPaths: [Path.Combine(Path.GetTempPath(), "only-this-folder")]);

        var error = await Assert.ThrowsAsync<McpException>(() => server.Tools.IndexFolderAsync(server.Docs.Path));

        Assert.Contains("DOCSRAG_ALLOWED_PATHS", error.Message);
    }

    [Fact]
    public async Task Index_folder_reports_what_changed()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");

        var result = await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        Assert.Contains("1 added, 0 updated, 0 unchanged, 0 removed", result);
    }

    [Fact]
    public async Task Files_without_text_are_named_by_index_folder_and_list_sources()
    {
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        var scan = _server.Docs.Write("scan.md", "  \n\n  ");

        var indexed = await _server.Tools.IndexFolderAsync(_server.Docs.Path);
        var listed = await _server.Tools.ListSourcesAsync();
        var again = await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        Assert.Contains($"1 files have no text to search, so search can't find them. A scanned PDF needs OCR first, for example with OCRmyPDF:\n- {scan}", indexed);
        Assert.Contains($"- {scan} (no text found, indexed ", listed);
        Assert.Contains("guide.md (1 chunks, indexed ", listed);
        Assert.DoesNotContain("no text", again);
    }

    [Fact]
    public async Task List_sources_starts_with_the_index_file_and_its_embedding_model()
    {
        var empty = await _server.Tools.ListSourcesAsync();
        Assert.StartsWith($"Index: {_server.Options.DatabasePath} (", empty);
        Assert.Contains($"will be built with {_server.Options.EmbeddingModelId}", empty);
        Assert.Contains("The index is empty", empty);

        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        var listed = await _server.Tools.ListSourcesAsync();
        Assert.StartsWith($"Index: {_server.Options.DatabasePath} (", listed.Split('\n')[0]);
        Assert.EndsWith($"KB), built with {_server.Options.EmbeddingModelId}", listed.Split('\n')[0]);
        Assert.Contains("1 indexed files", listed);
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1023, "1023 bytes")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(13_002_342, "12.4 MB")]
    public void Index_size_is_readable(long bytes, string expected) =>
        Assert.Equal(expected, DocsRagMcp.Tools.DocsTools.FormatSize(bytes));

    [Fact]
    public async Task Sources_can_be_listed_and_removed()
    {
        var guide = _server.Docs.Write("guide.md", "# Setup\nInstall the app.");
        await _server.Tools.IndexFolderAsync(_server.Docs.Path);

        Assert.Contains(guide, await _server.Tools.ListSourcesAsync());
        Assert.Contains("Removed", await _server.Tools.RemoveFromIndexAsync(guide));
        Assert.Contains("empty", await _server.Tools.ListSourcesAsync());
    }

    [Fact]
    public async Task Dry_run_on_an_index_built_with_another_model_says_so()
    {
        var store = new ChunkStore(_server.Options.DatabasePath);
        await store.CheckEmbeddingModelAsync("openai/another-model", claimIfUnset: true);
        await store.ReplaceSourceAsync(_server.Docs.Combine("old.md"), "h1", []);
        _server.Docs.Write("guide.md", "# Setup\nInstall the app.");

        var error = await Assert.ThrowsAsync<McpException>(
            () => _server.Tools.IndexFolderAsync(_server.Docs.Path, dryRun: true));

        Assert.Contains("openai/another-model", error.Message);
    }
}
