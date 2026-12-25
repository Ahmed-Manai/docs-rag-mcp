using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class RtfReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Text_escapes_and_paragraphs_are_read()
    {
        var part = Assert.Single(DocumentReader.Read(WriteRtf("simple.rtf",
            @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}\f0 Caf\'e9 \b bold\b0\par Line two\u8212?end}")));

        Assert.Equal((null, "Café bold\nLine two—end"), (part.Location, part.Text));
    }

    [Fact]
    public void Groups_that_hold_no_document_text_are_skipped()
    {
        var text = DocumentReader.RtfToText(
            @"{\rtf1{\fonttbl{\f0 Arial;}}{\colortbl;\red0\green0\blue0;}{\stylesheet{\s0 Normal;}}"
            + @"{\info{\title Secret title}}{\*\generator Made by test;}{\pict\pngblip 89504e47}Visible.}");

        Assert.Equal("Visible.", text);
    }

    [Fact]
    public void Escaped_braces_are_text_not_groups()
    {
        Assert.Equal("{not a group}", DocumentReader.RtfToText(@"{\rtf1 \{not a group\}}"));
    }

    [Fact]
    public void The_fallback_after_a_unicode_escape_is_skipped_by_uc()
    {
        Assert.Equal("é!", DocumentReader.RtfToText(@"{\rtf1\uc2\u233??!}"));
        // A negative \u value wraps around to the character above it.
        Assert.Equal("ﬁ", DocumentReader.RtfToText(@"{\rtf1\u-1279?}"));
    }

    [Fact]
    public void Line_and_tab_controls_become_whitespace()
    {
        Assert.Equal("a\tb\nc", DocumentReader.RtfToText(@"{\rtf1 a\tab b\line c}"));
    }

    [Fact]
    public void Word_punctuation_control_words_and_windows_1252_bytes_are_text()
    {
        Assert.Equal("Don’t panic – it’s fine — really. “Quoted” • item",
            DocumentReader.RtfToText(@"{\rtf1\ansi Don\rquote t panic \endash  it\rquote s fine \emdash  really. \ldblquote Quoted\rdblquote  \bullet  item}"));

        // TextEdit and Word write curly quotes and dashes as \ansicpg1252 bytes.
        Assert.Equal("Don’t panic – it’s fine.…",
            DocumentReader.RtfToText(@"{\rtf1\ansicpg1252 Don\'92t panic \'96 it\'92s fine.\'85}"));

        // Another code page keeps the old Latin-1 reading.
        Assert.Equal("Don\u0092t", DocumentReader.RtfToText(@"{\rtf1\ansicpg1251 Don\'92t}"));
    }

    [Fact]
    public void Table_cells_and_pages_keep_their_shape()
    {
        Assert.Equal("Tier | Price\nTeam | $20\nFirst page\nSecond",
            DocumentReader.RtfToText(@"{\rtf1 Tier\cell Price\row Team\cell $20\row First page\page Second}"));
    }

    [Fact]
    public void An_empty_document_has_no_parts()
    {
        Assert.Empty(DocumentReader.Read(WriteRtf("empty.rtf", @"{\rtf1 }")));
    }

    [Theory]
    [InlineData("notes.rtf")]
    [InlineData("NOTES.RTF")]
    public void Rtf_extensions_are_supported(string name) => Assert.True(DocumentReader.IsSupported(name));

    private string WriteRtf(string name, string rtf)
    {
        var path = _folder.Combine(name);
        File.WriteAllText(path, rtf);
        return path;
    }

    [Fact]
    public void A_backslash_at_the_end_of_a_line_is_a_paragraph_break()
    {
        // How macOS TextEdit writes paragraphs.
        var part = Assert.Single(DocumentReader.Read(WriteRtf("textedit.rtf",
            "{\\rtf1\\ansi\\cocoartf2639\n\\f0\\fs24 \\cf0 Welcome!\\\nFirst of all, thanks.\\\r\nBye.}")));

        Assert.Equal("Welcome!\nFirst of all, thanks.\nBye.", part.Text);
    }
}
