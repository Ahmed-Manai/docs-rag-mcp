using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace DocsRagMcp.Ingestion;

/// <summary>
/// The text of a PDF page from PdfPig's <see cref="ContentOrderTextExtractor"/>, with a blank line
/// between paragraphs and the word spaces it misses in tightly justified lines put back.
/// </summary>
/// <remarks>
/// A wider gap between two lines, such as before a heading or around an equation, becomes a blank
/// line. <see cref="TextChunker"/> splits at blank lines, so a page longer than one chunk is split
/// between paragraphs rather than in the middle of one.
///
/// <see cref="ContentOrderTextExtractor"/> counts a gap between two letters as a space only when it
/// is over 22% of the font size. Justified lines set tightly, as TeX does, have word spaces of about
/// 17%, and PDFs from TeX don't draw space characters, so such lines came out as one long word
/// ("Wheretheprojectionsareparametermatrices"). Here a narrower gap, down to 12%, is also a space
/// when it is clearly wider than the median of up to 8 gaps on each side of it on the same line: most
/// of those are between the letters of a word, close to 0 apart, while letter-spaced text has even
/// gaps that never stand out, also next to a kerned pair such as "TA" whose gap is narrower. A gap
/// with no other gaps on its line to compare with is left as PdfPig wrote it, so a letter-spaced
/// "NO" stays one word. Nothing else in PdfPig's text changes. The same rule is proposed to PdfPig in https://github.com/UglyToad/PdfPig/pull/1595;
/// once a PdfPig release has it, this class can go.
/// </remarks>
internal static class PdfText
{
    // As fractions of the font size.
    private const double NarrowestSpace = 0.12;
    private const double StandsOut = 0.06;
    private const int GapsPerSide = 8;

    public static string Read(Page page)
    {
        // PdfPig ends lines with Environment.NewLine; the text is the same on every system.
        var text = ContentOrderTextExtractor.GetText(page, addDoubleNewline: true).ReplaceLineEndings("\n");
        var letters = page.Letters;
        var result = new StringBuilder(text.Length + 64);
        var position = 0;
        Letter? last = null;

        for (var i = 0; i < letters.Count; i++)
        {
            var value = letters[i].Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                // PdfPig writes a space letter, or drops it at the start of a line. Either way, what it
                // wrote is copied with the next visible letter.
                continue;
            }

            var at = text.IndexOf(value, position, StringComparison.Ordinal);
            if (at < 0 || !string.IsNullOrWhiteSpace(text[position..at]))
            {
                // The letters don't line up with the text, which PdfPig doesn't do today; keep its text.
                return text;
            }

            result.Append(text, position, at - position);
            if (at == position && last is not null && IsNarrowSpace(letters, i, last))
            {
                result.Append(' ');
            }

            result.Append(value);
            position = at + value.Length;
            last = letters[i];
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    /// <summary>
    /// Whether the gap before the letter at <paramref name="index"/>, which PdfPig wrote right after
    /// <paramref name="previous"/> on the same line, is a word space too narrow for PdfPig to notice.
    /// </summary>
    private static bool IsNarrowSpace(IReadOnlyList<Letter> letters, int index, Letter previous)
    {
        var size = previous.PointSize;
        var gap = letters[index].StartBaseLine.X - previous.EndBaseLine.X;
        if (gap <= size * NarrowestSpace)
        {
            return false;
        }

        var median = MedianGapAround(letters, index);
        return median.HasValue && gap > median.Value + size * StandsOut;
    }

    /// <summary>
    /// The median of up to <see cref="GapsPerSide"/> gaps on each side of the letter at
    /// <paramref name="index"/> on the same line, without the gap before it, or null when there are none.
    /// </summary>
    private static double? MedianGapAround(IReadOnlyList<Letter> letters, int index)
    {
        var gaps = new List<double>(2 * GapsPerSide);
        foreach (var step in (ReadOnlySpan<int>)[-1, 1])
        {
            var count = 0;
            for (var i = index + step; i > 0 && i < letters.Count && count < GapsPerSide; i += step)
            {
                var previous = letters[i - 1];
                if (Math.Abs(previous.StartBaseLine.Y - letters[i].StartBaseLine.Y) > previous.PointSize * 0.1)
                {
                    break;
                }

                if (GapBefore(letters, i) is { } gap)
                {
                    gaps.Add(gap);
                    count++;
                }
            }
        }

        if (gaps.Count == 0)
        {
            return null;
        }

        gaps.Sort();
        return gaps[gaps.Count / 2];
    }

    /// <summary>The gap before the letter at <paramref name="index"/>, when it and the letter before it are visible and on one line.</summary>
    private static double? GapBefore(IReadOnlyList<Letter> letters, int index)
    {
        if (index <= 0 || index >= letters.Count)
        {
            return null;
        }

        var previous = letters[index - 1];
        var letter = letters[index];
        if (string.IsNullOrWhiteSpace(previous.Value) || string.IsNullOrWhiteSpace(letter.Value)
            || Math.Abs(previous.StartBaseLine.Y - letter.StartBaseLine.Y) > previous.PointSize * 0.1)
        {
            return null;
        }

        return letter.StartBaseLine.X - previous.EndBaseLine.X;
    }
}
