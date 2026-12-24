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

    [Fact]
    public void A_time_range_starts_a_new_cue_even_without_a_blank_line_before_it()
    {
        const string vtt = """
            WEBVTT

            00:04:46.470 --> 00:05:04.080 align:start position:0%
            yeah
            <c.colorCCCCCC>what</c>
            00:05:04.080 --> 00:05:05.069 align:start position:0%
            this<00:05:04.199><c> will</c><c.colorE5E5E5><00:05:04.379><c> happen</c></c>
            """;

        Assert.Equal("yeah what\nthis will happen", Assert.Single(DocumentReader.SplitWebVtt(vtt)).Text);
    }

    [Fact]
    public void Srt_override_blocks_are_dropped()
    {
        const string srt = """
            1
            00:00:01,000 --> 00:00:03,000
            {\an8}-Où on se gare ?

            2
            00:00:03,500 --> 00:00:05,000
            {\i1}Là-bas{\i0}, 2 < 3 {not a tag}.
            """;

        Assert.Equal("-Où on se gare ?\nLà-bas, 2 < 3 {not a tag}.", Assert.Single(DocumentReader.SplitSrt(srt)).Text);
    }

    [Fact]
    public void A_line_of_spaces_right_after_the_time_range_does_not_end_the_cue()
    {
        const string vtt = "WEBVTT\nKind: captions\nLanguage: en\n\n"
            + "00:00:00.000 --> 00:00:02.330 align:start position:0%\n \nwelcome<00:00:00.480><c> to</c><00:00:00.840><c> the</c><00:00:01.200><c> course</c>\n\n"
            + "00:00:02.340 --> 00:00:05.000 align:start position:0%\n \ntoday<00:00:02.900><c> we</c><00:00:03.100><c> look</c>\n";

        Assert.Equal("welcome to the course\ntoday we look", Assert.Single(DocumentReader.SplitWebVtt(vtt)).Text);
    }

    [Fact]
    public void Youtube_automatic_captions_read_each_sentence_once()
    {
        var vtt = "WEBVTT\nKind: captions\nLanguage: en\n\n"
            + "00:00:00.000 --> 00:00:02.330 align:start position:0%\n \n"
            + "welcome<00:00:00.480><c> to</c><00:00:00.840><c> the</c><00:00:01.200><c> course</c>\n\n"
            + "00:00:02.330 --> 00:00:02.340 align:start position:0%\nwelcome to the course\n \n\n"
            + "00:00:02.340 --> 00:00:05.000 align:start position:0%\nwelcome to the course\n"
            + "today<00:00:02.900><c> we</c><00:00:03.100><c> look</c>"
            + "<00:00:03.400><c> at</c><00:00:03.700><c> indexes</c>\n";

        Assert.Equal(
            "welcome to the course\ntoday we look at indexes",
            Assert.Single(DocumentReader.SplitWebVtt(vtt)).Text);
    }

    [Fact]
    public void WebVtt_kind_and_language_header_lines_do_not_show_up()
    {
        const string vtt = """
            WEBVTT
            Kind: captions
            Language: en

            00:00:00.000 --> 00:00:02.000
            Welcome to the course.
            """;

        var part = Assert.Single(DocumentReader.SplitWebVtt(vtt));

        Assert.Equal("Welcome to the course.", part.Text);
        Assert.DoesNotContain("Kind:", part.Text);
        Assert.DoesNotContain("Language:", part.Text);
    }

    [Fact]
    public void Normal_subtitles_whose_cues_do_not_repeat_read_as_before()
    {
        const string vtt = """
            WEBVTT

            00:00:01.000 --> 00:00:04.000
            First line of the cue
            continues on the second line.

            00:00:05.000 --> 00:00:08.000
            A different cue follows.

            00:00:09.000 --> 00:00:12.000
            And a third one ends the file.
            """;

        Assert.Equal(
            "First line of the cue continues on the second line.\nA different cue follows.\nAnd a third one ends the file.",
            Assert.Single(DocumentReader.SplitWebVtt(vtt)).Text);
    }

    [Fact]
    public void A_caption_line_that_returns_after_another_line_is_kept()
    {
        const string vtt = """
            WEBVTT

            00:00:01.000 --> 00:00:02.000
            Welcome back.

            00:00:03.000 --> 00:00:04.000
            Today we look at indexes.

            00:00:05.000 --> 00:00:06.000
            Welcome back.
            """;

        Assert.Equal(
            "Welcome back.\nToday we look at indexes.\nWelcome back.",
            Assert.Single(DocumentReader.SplitWebVtt(vtt)).Text);
    }

    [Fact]
    public void Two_teams_cues_from_the_same_speaker_are_still_joined_into_one_line()
    {
        const string vtt = """
            WEBVTT

            0:0:0.0 --> 0:0:2.000
            <v Amira Ben Salah>Yes.</v>

            0:0:2.000 --> 0:0:4.000
            <v Amira Ben Salah>Yes.</v>

            0:0:4.000 --> 0:0:6.000
            <v Tom Weber>Agreed.</v>
            """;

        Assert.Equal(
            "Amira Ben Salah: Yes. Yes.\nTom Weber: Agreed.",
            Assert.Single(DocumentReader.SplitWebVtt(vtt)).Text);
    }
}
