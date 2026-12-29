using System.Text;
using System.Text.RegularExpressions;

namespace DocsRagMcp.Ingestion;

/// <summary>
/// Splits text into chunks small enough to embed. It cuts at paragraph breaks where it can,
/// falls back to word boundaries for very long paragraphs, and repeats the end of each chunk
/// at the start of the next one so an idea that spans the cut can still be found.
/// </summary>
public sealed partial class TextChunker
{
    private const string Separator = "\n\n";
    private static readonly char[] Whitespace = [' ', '\n', '\t'];

    private readonly int _maxChars;
    private readonly int _overlapChars;

    public TextChunker(int maxChars = 1200, int overlapChars = 200)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 50);
        ArgumentOutOfRangeException.ThrowIfNegative(overlapChars);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(overlapChars, maxChars / 2);

        _maxChars = maxChars;
        _overlapChars = overlapChars;
    }

    public IReadOnlyList<string> Split(string text)
    {
        text = text.ReplaceLineEndings("\n").Trim();
        if (text.Length == 0)
        {
            return [];
        }

        if (text.Length <= _maxChars)
        {
            return [text];
        }

        var pieces = ParagraphBreak().Split(text)
            .Select(paragraph => paragraph.Trim())
            .Where(paragraph => paragraph.Length > 0)
            .SelectMany(paragraph => paragraph.Length <= _maxChars
                ? [(Text: paragraph, IsContinuation: false)]
                : SplitAtWords(paragraph));

        var chunks = new List<string>();
        var current = new List<(string Text, bool IsContinuation)>();
        var currentLength = 0;

        foreach (var (piece, isContinuation) in pieces)
        {
            // Parts of one paragraph are joined by a space, different paragraphs by a blank line
            var separator = isContinuation ? " " : Separator;

            if (current.Count > 0 && currentLength + separator.Length + piece.Length > _maxChars)
            {
                // A chunk must not end with the heading of the next section: that heading
                // belongs with the text after it, so it starts the next chunk instead,
                // without the overlap, which is the previous section's last sentences.
                if (current.Count > 1 && !current[^1].IsContinuation && LooksLikeHeading(current[^1].Text))
                {
                    var heading = current[^1];
                    current.RemoveAt(current.Count - 1);
                    chunks.Add(Join(current));
                    current.Clear();
                    current.Add(heading);
                    currentLength = heading.Text.Length;

                    if (currentLength + separator.Length + piece.Length > _maxChars)
                    {
                        chunks.Add(heading.Text);
                        current.Clear();
                        currentLength = 0;
                    }
                }
                else
                {
                    var chunk = Join(current);
                    chunks.Add(chunk);
                    current.Clear();
                    currentLength = 0;

                    var overlap = Tail(chunk);
                    if (overlap.Length > 0 && overlap.Length + separator.Length + piece.Length <= _maxChars)
                    {
                        current.Add((overlap, false));
                        currentLength = overlap.Length;
                    }
                }
            }

            if (current.Count > 0)
            {
                currentLength += separator.Length;
            }

            current.Add((piece, isContinuation));
            currentLength += piece.Length;
        }

        if (current.Count > 0)
        {
            chunks.Add(Join(current));
        }

        return chunks;

        static string Join(List<(string Text, bool IsContinuation)> pieces)
        {
            var joined = new StringBuilder(pieces[0].Text);
            foreach (var (text, isContinuation) in pieces.Skip(1))
            {
                joined.Append(isContinuation ? " " : Separator).Append(text);
            }

            return joined.ToString();
        }
    }

    /// <summary>
    /// Splits a table read one row per line. Chunks break between rows, never inside one,
    /// and each starts with <paramref name="header"/>, so a row far down a sheet still comes
    /// with its column names. Rows don't overlap between chunks: each row stands on its own.
    /// A row too long for one chunk is split between words, and a header longer than half a
    /// chunk isn't repeated, because it would leave too little room for rows.
    /// </summary>
    public IReadOnlyList<string> SplitRows(string text, string header)
    {
        text = text.ReplaceLineEndings("\n").Trim();
        header = header.Trim();
        if (text.Length <= _maxChars || header.Length == 0 || header.Length > _maxChars / 2)
        {
            return Split(text);
        }

        var rows = text.Split('\n').Select(row => row.Trim()).Where(row => row.Length > 0).ToList();
        if (rows.Count > 0 && rows[0] == header)
        {
            rows.RemoveAt(0);
        }

        var chunks = new List<string>();
        var current = new StringBuilder(header);

        foreach (var row in rows)
        {
            if (header.Length + 1 + row.Length > _maxChars)
            {
                Flush();
                chunks.AddRange(SplitAtWords(row).Select(piece => piece.Text));
                continue;
            }

            if (current.Length + 1 + row.Length > _maxChars)
            {
                Flush();
            }

            current.Append('\n').Append(row);
        }

        Flush();
        return chunks;

        void Flush()
        {
            if (current.Length > header.Length)
            {
                chunks.Add(current.ToString());
            }

            current.Clear().Append(header);
        }
    }

    private IEnumerable<(string Text, bool IsContinuation)> SplitAtWords(string paragraph)
    {
        var start = 0;
        var isContinuation = false;
        while (start < paragraph.Length)
        {
            var length = Math.Min(_maxChars, paragraph.Length - start);

            if (start + length < paragraph.Length)
            {
                var cut = paragraph.LastIndexOfAny(Whitespace, start + length - 1, length);
                if (cut > start)
                {
                    length = cut - start;
                }
            }

            var piece = paragraph.Substring(start, length).Trim();
            if (piece.Length > 0)
            {
                yield return (piece, isContinuation);
                isContinuation = true;
            }

            start += length;
            while (start < paragraph.Length && char.IsWhiteSpace(paragraph[start]))
            {
                start++;
            }
        }
    }

    /// <summary>
    /// A short single line that doesn't end like a sentence, such as "4 Why Self-Attention".
    /// </summary>
    private static bool LooksLikeHeading(string paragraph) =>
        paragraph.Length <= 80
        && !paragraph.Contains('\n')
        && paragraph[^1] is not ('.' or ',' or ';' or ':' or '?' or '!');

    /// <summary>The last <c>overlapChars</c> of a chunk, starting at a word boundary.</summary>
    private string Tail(string chunk)
    {
        if (_overlapChars == 0 || chunk.Length <= _overlapChars)
        {
            return string.Empty;
        }

        var boundary = chunk.IndexOfAny(Whitespace, chunk.Length - _overlapChars);
        return boundary < 0 ? string.Empty : chunk[(boundary + 1)..].Trim();
    }

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex ParagraphBreak();
}
