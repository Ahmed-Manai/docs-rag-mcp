using System.Net;
using System.Text.RegularExpressions;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    /// <summary>
    /// Reads a WebVTT transcript or subtitle file as one part with no location. Drops the
    /// <c>WEBVTT</c> header, cue numbers or names, time ranges, and <c>NOTE</c>/<c>STYLE</c>/<c>REGION</c>
    /// blocks. Voice tags (<c>&lt;v Name&gt;</c>) become <c>Name: </c>, other tags are stripped,
    /// consecutive cues from the same speaker are joined into one line, and a caption line that
    /// repeats the line just before it (YouTube's rolling automatic captions) is kept only once.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitWebVtt(string text) =>
        SplitTranscript(text, isWebVtt: true);

    /// <summary>
    /// Reads a SubRip (<c>.srt</c>) subtitle file as one part with no location, dropping cue
    /// numbers and time ranges and stripping inline markup tags and override blocks such as <c>{\an8}</c>.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitSrt(string text) =>
        SplitTranscript(text, isWebVtt: false);

    private static IReadOnlyList<DocumentPart> SplitTranscript(string text, bool isWebVtt)
    {
        var normalized = text.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        var rawLines = normalized.Split('\n');

        var output = new List<string>();
        string? lastSpeaker = null;
        string? lastCaptionLine = null;

        var block = new List<string>();
        for (var i = 0; i <= rawLines.Length; i++)
        {
            // YouTube's captions put a line of spaces right after the time range: it is part of
            // the cue, not the blank line that ends it.
            if (i < rawLines.Length
                && (!string.IsNullOrWhiteSpace(rawLines[i])
                    || (rawLines[i].Length > 0 && block.Count > 0 && CueTiming().IsMatch(block[^1].Trim()))))
            {
                // youtube-dl and some subtitle editors leave out the blank line between cues,
                // so a second time range starts the next cue.
                if (CueTiming().IsMatch(rawLines[i].Trim()) && block.Exists(line => CueTiming().IsMatch(line.Trim())))
                {
                    ProcessBlock(block, isWebVtt, output, ref lastSpeaker, ref lastCaptionLine);
                    block.Clear();
                }

                block.Add(rawLines[i]);
                continue;
            }

            if (block.Count > 0)
            {
                ProcessBlock(block, isWebVtt, output, ref lastSpeaker, ref lastCaptionLine);
                block.Clear();
            }
        }

        return output.Count == 0 ? [] : [new DocumentPart(string.Join('\n', output), null)];
    }

    private static void ProcessBlock(List<string> block, bool isWebVtt, List<string> output, ref string? lastSpeaker, ref string? lastCaptionLine)
    {
        if (isWebVtt && IsSkippedWebVttBlock(block[0].TrimStart()))
        {
            return;
        }

        var timingIndex = -1;
        for (var i = 0; i < block.Count; i++)
        {
            if (CueTiming().IsMatch(block[i].Trim()))
            {
                timingIndex = i;
                break;
            }
        }

        if (timingIndex < 0 || timingIndex + 1 >= block.Count)
        {
            return;
        }

        var cueLines = new List<string>(block.Count - timingIndex - 1);
        for (var i = timingIndex + 1; i < block.Count; i++)
        {
            var trimmed = block[i].Trim();
            if (trimmed.Length > 0)
            {
                cueLines.Add(trimmed);
            }
        }

        if (cueLines.Count == 0)
        {
            return;
        }

        var rawCue = string.Join(' ', cueLines);
        string? speaker = null;
        var hasVoiceTag = false;

        if (isWebVtt && VoiceTag().Match(rawCue) is { Success: true } voice)
        {
            hasVoiceTag = true;
            speaker = CleanTranscriptText(voice.Groups["speaker"].Value);
            if (speaker.Length == 0)
            {
                speaker = null;
            }

            rawCue = rawCue.Remove(voice.Index, voice.Length);
        }

        string cueText;
        if (hasVoiceTag)
        {
            // Teams transcripts do not repeat lines, so voice cues are read exactly as before,
            // including the joining of consecutive cues from the same speaker below.
            cueText = CleanTranscriptText(rawCue);
            if (cueText.Length == 0)
            {
                return;
            }
        }
        else
        {
            // YouTube's automatic captions scroll two lines at a time, so each cue repeats the
            // line before it. Compare cleaned lines one by one, before joining the cue, and
            // keep a line only when it differs from the last line added to the output.
            var keptLines = new List<string>(cueLines.Count);
            foreach (var cueLine in cueLines)
            {
                var cleaned = CleanTranscriptText(cueLine);
                if (cleaned.Length == 0
                    || string.Equals(cleaned, lastCaptionLine, StringComparison.Ordinal))
                {
                    continue;
                }

                keptLines.Add(cleaned);
                lastCaptionLine = cleaned;
            }

            if (keptLines.Count == 0)
            {
                return;
            }

            cueText = string.Join(' ', keptLines);
        }

        if (speaker is not null && string.Equals(speaker, lastSpeaker, StringComparison.Ordinal))
        {
            output[^1] = output[^1] + " " + cueText;
        }
        else
        {
            output.Add(speaker is null ? cueText : $"{speaker}: {cueText}");
            lastSpeaker = speaker;
        }

        if (hasVoiceTag)
        {
            // The voice cue itself is never skipped, but its text is now the last line added,
            // so a plain cue after it is compared with it rather than with an earlier line.
            lastCaptionLine = cueText;
        }
    }

    private static bool IsSkippedWebVttBlock(string firstLine) =>
        StartsWithKeyword(firstLine, "WEBVTT")
        || StartsWithKeyword(firstLine, "NOTE")
        || StartsWithKeyword(firstLine, "STYLE")
        || StartsWithKeyword(firstLine, "REGION");

    private static bool StartsWithKeyword(string line, string keyword) =>
        line.StartsWith(keyword, StringComparison.Ordinal)
        && (line.Length == keyword.Length || char.IsWhiteSpace(line[keyword.Length]));

    private static string CleanTranscriptText(string raw)
    {
        var stripped = SubtitleOverrideTag().Replace(InlineCueTag().Replace(raw, string.Empty), string.Empty);
        var decoded = WebUtility.HtmlDecode(stripped).Replace('\u00A0', ' ');
        return Collapse(decoded);
    }

    [GeneratedRegex(@"^\d{1,2}:\d{1,2}(?::\d{1,2})?[.,]\d{1,3}\s*-->\s*\d{1,2}:\d{1,2}(?::\d{1,2})?[.,]\d{1,3}(?:\s|$)")]
    private static partial Regex CueTiming();

    [GeneratedRegex(@"<v(?:\.[^>\s]*)*\s+(?<speaker>[^>]+)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VoiceTag();

    [GeneratedRegex(@"<(?:/?[a-zA-Z][^>]*|\d{1,2}:\d{1,2}(?::\d{1,2})?[.,]\d{1,3})>")]
    private static partial Regex InlineCueTag();

    // SubRip files converted from ASS/SSA keep override blocks such as {\an8} or {\i1}.
    [GeneratedRegex(@"\{\\[^}]*\}")]
    private static partial Regex SubtitleOverrideTag();
}
