using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class NotebookReaderTests
{
    [Fact]
    public void Reads_markdown_and_code_in_order_without_outputs_or_raw_cells()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("analysis.IPYNB");
        File.WriteAllText(path, """
            {"cells":[
              {"cell_type":"markdown","source":["# Results\n","Two ","samples."]},
              {"cell_type":"code","source":"```\n# inside code\n```\n","outputs":[{"text":"excluded output"}]},
              {"cell_type":"raw","source":"excluded raw text"},
              {"cell_type":"markdown","source":"## Summary\nDone."}
            ]}
            """);

        Assert.True(DocumentReader.IsSupported(path));
        Assert.Equal([
            new DocumentPart("# Results\nTwo samples.\n\n````\n```\n# inside code\n```\n````", "Results"),
            new DocumentPart("## Summary\nDone.", "Summary"),
        ], DocumentReader.Read(path));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"cells\":null}")]
    public void Reports_an_unreadable_notebook(string json)
    {
        using var folder = new TempFolder();
        var path = folder.Combine("broken.ipynb");
        File.WriteAllText(path, json);

        Assert.Throws<InvalidDataException>(() => DocumentReader.Read(path));
    }
}
