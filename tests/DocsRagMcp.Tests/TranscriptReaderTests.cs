using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public class TranscriptReaderTests
{
    [Fact]
    public void WebVtt_teams_transcript_reads_speakers_as_lines()
    {
        const string vtt = """
            WEBVTT

            0:0:0.0 --> 0:0:5.320
            <v Amira Ben Salah>Let's keep the hotel limit at 180 euros for Paris.</v>

            0:0:5.320 --> 0:0:9.100
            <v Tom Weber>Agreed, and 120 for Tunis.</v>
            """;

        var part = Assert.Single(DocumentReader.SplitWebVtt(vtt));

        Assert.Null(part.Location);
        Assert.Equal(
            "Amira Ben Salah: Let's keep the hotel limit at 180 euros for Paris.\nTom Weber: Agreed, and 120 for Tunis.",
            part.Text);
    }

    [Fact]
    public void WebVtt_consecutive_cues_from_the_same_speaker_become_one_line()
    {
        const string vtt = """
            WEBVTT

            0:0:0.0 --> 0:0:3.000
            <v Amira Ben Salah>Let's keep the hotel limit</v>

            0:0:3.000 --> 0:0:6.000
            <v Amira Ben Salah>at 180 euros for Paris.</v>

            0:0:6.000 --> 0:0:9.000
            <v Tom Weber>Agreed.</v>
            """;

        var part = Assert.Single(DocumentReader.SplitWebVtt(vtt));

        Assert.Equal(
            "Amira Ben Salah: Let's keep the hotel limit at 180 euros for Paris.\nTom Weber: Agreed.",
            part.Text);
    }

    [Fact]
    public void WebVtt_drops_notes_styles_cue_numbers_and_inline_tags_and_decodes_entities()
    {
        const string vtt = """
            WEBVTT

            STYLE
            ::cue {
              color: yellow;
            }

            NOTE This comment should not appear
            even across multiple lines.

            1
            00:00:01.000 --> 00:00:04.500 align:start
            <i>Welcome</i> to <c.highlight>R&amp;D</c> &lt;2026&gt; <00:00:02.500><b>review</b>.
            """;

        var part = Assert.Single(DocumentReader.SplitWebVtt(vtt));

        Assert.Equal("Welcome to R&D <2026> review.", part.Text);
        Assert.DoesNotContain("NOTE", part.Text);
        Assert.DoesNotContain("yellow", part.Text);
        Assert.DoesNotContain("<i>", part.Text);
    }

    [Fact]
    public void Srt_reads_two_cues_including_a_two_line_cue()
    {
        const string srt = """
            1
            00:00:01,000 --> 00:00:04,000
            First line of the cue
            continues on the second line.

            2
            00:00:05,320 --> 00:00:09,100
            <i>Second</i> cue with A &amp; B.
            """;

        var part = Assert.Single(DocumentReader.SplitSrt(srt));

        Assert.Null(part.Location);
        Assert.Equal(
            "First line of the cue continues on the second line.\nSecond cue with A & B.",
            part.Text);
    }

    [Fact]
    public void CrLf_line_endings_are_handled_in_webvtt_and_srt()
    {
        var vtt = "WEBVTT\r\n\r\n0:0:0.0 --> 0:0:2.0\r\n<v Alice>Hello there.</v>\r\n\r\n0:0:2.0 --> 0:0:4.0\r\n<v Bob>Hi Alice.</v>\r\n";
        var srt = "1\r\n00:00:00,000 --> 00:00:02,000\r\nLine one\r\nline two\r\n\r\n2\r\n00:00:02,500 --> 00:00:04,000\r\nDone.\r\n";

        var vttPart = Assert.Single(DocumentReader.SplitWebVtt(vtt));
        var srtPart = Assert.Single(DocumentReader.SplitSrt(srt));

        Assert.Equal("Alice: Hello there.\nBob: Hi Alice.", vttPart.Text);
        Assert.Equal("Line one line two\nDone.", srtPart.Text);
    }

    [Theory]
    [InlineData("meeting.vtt", "WEBVTT\n\n0:0:0.0 --> 0:0:2.0\n<v Sam>Decision logged.</v>\n", "Sam: Decision logged.")]
    [InlineData("talk.SRT", "1\n00:00:00,000 --> 00:00:02,000\nSubtitle text.\n", "Subtitle text.")]
    public void Read_supports_vtt_and_srt_files(string fileName, string content, string expected)
    {
        using var folder = new TempFolder();
        var path = folder.Write(fileName, content);

        Assert.True(DocumentReader.IsSupported(path));
        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Null(part.Location);
        Assert.Equal(expected, part.Text);
    }

    [Fact]
    public void Empty_transcript_has_no_parts()
    {
        Assert.Empty(DocumentReader.SplitWebVtt("WEBVTT\n\nNOTE empty file\n"));
        Assert.Empty(DocumentReader.SplitSrt("   \r\n  "));
    }
}
