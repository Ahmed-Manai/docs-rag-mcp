namespace DocsRagMcp.Tests;

public class QueryAliasesTests
{
    private static readonly QueryAliases Aliases = QueryAliases.Parse(
        """
        # what people say = what the documents say
        middleware = filters

        in-proc, in-process, in process = in-memory transport
        """,
        "aliases.txt");

    [Fact]
    public void Adds_the_documents_terms_to_a_question_that_uses_an_alias()
    {
        Assert.Equal(2, Aliases.Count);
        Assert.Equal("How to implement a \"tool middleware\"? filters", Aliases.Expand("How to implement a \"tool middleware\"?"));
        Assert.Equal("In-proc MCP server. in-memory transport", Aliases.Expand("In-proc MCP server."));
        Assert.Equal("Run it in   process in-memory transport", Aliases.Expand("Run it in   process"));
    }

    [Fact]
    public void Leaves_other_questions_unchanged()
    {
        Assert.Equal("How do I log tool calls?", Aliases.Expand("How do I log tool calls?"));
        Assert.Equal("Is a middlewareish thing supported?", Aliases.Expand("Is a middlewareish thing supported?"));
        Assert.Equal("Middleware or filters?", Aliases.Expand("Middleware or filters?"));
        Assert.Equal("anything", QueryAliases.None.Expand("anything"));
    }

    [Theory]
    [InlineData("middleware")]
    [InlineData("= filters")]
    [InlineData("middleware =")]
    [InlineData(" , = filters")]
    public void Rejects_a_line_without_both_sides(string line)
    {
        var error = Assert.Throws<DocsRagConfigurationException>(() => QueryAliases.Parse($"# aliases\n{line}\n", "aliases.txt"));

        Assert.Contains("line 2 of 'aliases.txt'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reports_a_file_that_does_not_exist()
    {
        var path = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.txt");

        Assert.Throws<DocsRagConfigurationException>(() => QueryAliases.Load(path));
    }
}
