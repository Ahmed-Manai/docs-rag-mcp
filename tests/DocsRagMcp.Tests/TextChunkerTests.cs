using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public class TextChunkerTests
{
    [Fact]
    public void Short_text_is_a_single_chunk()
    {
        Assert.Equal(["Hello world."], new TextChunker(100, 20).Split("  Hello world.  "));
    }

    [Fact]
    public void Blank_text_has_no_chunks()
    {
        Assert.Empty(new TextChunker(100, 20).Split(" \n\n \r\n"));
    }

    [Fact]
    public void Long_text_is_split_at_paragraph_breaks_within_the_size_limit()
    {
        var paragraphs = Enumerable.Range(1, 10)
            .Select(i => $"Paragraph {i} " + string.Join(' ', Enumerable.Repeat("word", 10)))
            .ToList();

        var chunks = new TextChunker(200, 0).Split(string.Join("\n\n", paragraphs));

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 200));
        Assert.Equal(paragraphs, chunks.SelectMany(chunk => chunk.Split("\n\n")));
    }

    [Fact]
    public void Each_chunk_starts_with_the_end_of_the_previous_one()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 8).Select(i => $"Sentence {i} talks about topic {i} in some detail."));

        var chunks = new TextChunker(120, 40).Split(text);

        Assert.True(chunks.Count > 2);
        for (var i = 1; i < chunks.Count; i++)
        {
            var overlap = chunks[i].Split("\n\n")[0];
            Assert.True(overlap.Length <= 40, $"Overlap '{overlap}' is longer than 40 characters.");
            Assert.EndsWith(overlap, chunks[i - 1]);
        }
    }

    [Fact]
    public void Paragraph_longer_than_the_limit_is_split_between_words()
    {
        var words = Enumerable.Range(0, 300).Select(i => $"w{i}").ToList();

        var chunks = new TextChunker(100, 0).Split(string.Join(' ', words));

        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 100));
        Assert.Equal(words, chunks.SelectMany(chunk => chunk.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries)));
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(100, 50)]
    [InlineData(100, -1)]
    public void Invalid_sizes_are_rejected(int maxChars, int overlapChars)
    {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new TextChunker(maxChars, overlapChars));
    }

    [Fact]
    public void Table_rows_are_kept_whole_and_every_chunk_starts_with_the_header()
    {
        const string header = "Plan | Region | Price per seat";
        var rows = Enumerable.Range(1, 40).Select(i => $"Plan {i} | Region {i} | {i * 3}").ToList();

        var chunks = new TextChunker(200, 40).SplitRows(string.Join('\n', [header, .. rows]), header);

        Assert.True(chunks.Count > 2);
        Assert.All(chunks, chunk =>
        {
            Assert.True(chunk.Length <= 200);
            Assert.StartsWith(header + "\n", chunk);
        });
        Assert.Equal(rows, chunks.SelectMany(chunk => chunk.Split('\n').Skip(1)));
    }

    [Fact]
    public void A_short_table_is_one_chunk_and_a_row_longer_than_a_chunk_is_split_between_words()
    {
        var chunker = new TextChunker(100, 20);
        Assert.Equal(["Name | Age\nAda | 36"], chunker.SplitRows("Name | Age\nAda | 36", "Name | Age"));

        var longRow = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"w{i}"));
        var chunks = chunker.SplitRows($"Name | Notes\nAda | 36\n{longRow}\nBob | 41", "Name | Notes");

        Assert.Equal("Name | Notes\nAda | 36", chunks[0]);
        Assert.Equal("Name | Notes\nBob | 41", chunks[^1]);
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 100));
        Assert.Equal(longRow.Split(' '), chunks.Skip(1).SkipLast(1).SelectMany(chunk => chunk.Split(' ')));
    }

    [Fact]
    public void A_header_longer_than_half_a_chunk_is_not_repeated()
    {
        var chunker = new TextChunker(100, 20);
        var header = string.Join(" | ", Enumerable.Range(0, 12).Select(i => $"col{i}"));
        var text = string.Join('\n', [header, .. Enumerable.Range(0, 20).Select(i => $"row {i}")]);

        Assert.Equal(chunker.Split(text), chunker.SplitRows(text, header));
    }

    [Fact]
    public void A_long_paragraph_gets_no_paragraph_break_where_it_was_cut()
    {
        var words = Enumerable.Range(0, 30).Select(i => $"w{i:000}").ToArray();

        var chunks = new TextChunker(100, 20).Split(string.Join(' ', words));

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.DoesNotContain("\n\n", chunk));
        Assert.Equal(string.Join(' ', words[16..]), chunks[1]);
    }

    [Fact]
    public void A_chunk_does_not_end_with_the_heading_of_the_next_section()
    {
        const string first = "The model reads every position in the input at once and weighs them all.";
        const string heading = "4 Why Self-Attention";
        const string next = "Self-attention lets each position look at every other position directly.";

        var chunks = new TextChunker(100, 20).Split($"{first}\n\n{heading}\n\n{next}");

        Assert.Equal([first, $"{heading}\n\n{next}"], chunks);
    }

    [Fact]
    public void A_short_paragraph_ending_with_a_period_stays_at_the_end_of_a_chunk()
    {
        const string first = "The model reads every position in the input at once and weighs them all.";
        const string next = "Self-attention lets each position look at every other position directly.";

        var chunks = new TextChunker(100, 20).Split($"{first}\n\nSee the appendix.\n\n{next}");

        Assert.Equal($"{first}\n\nSee the appendix.", chunks[0]);
    }

    [Fact]
    public void A_chunk_holding_only_a_short_line_is_still_produced()
    {
        const string next = "A much longer paragraph follows the heading and fills the next chunk on its own here today.";

        var chunks = new TextChunker(100, 20).Split($"Short heading\n\n{next}");

        Assert.Equal(["Short heading", next], chunks);
    }

    [Fact]
    public void Short_paragraphs_keep_their_break_before_a_long_one()
    {
        var longParagraph = string.Join(' ', Enumerable.Range(0, 30).Select(i => $"w{i:000}"));
        var text = $"First short paragraph.\n\nSecond short paragraph.\n\n{longParagraph}";

        var chunks = new TextChunker(100, 20).Split(text);

        Assert.Equal("First short paragraph.\n\nSecond short paragraph.", chunks[0]);
    }
}
