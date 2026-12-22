using System.Globalization;
using System.Text;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    /// <summary>
    /// Reads Rich Text Format. RTF is plain text with control words: groups decide where text is,
    /// and escapes carry the characters. Only the first version of the format is handled - the
    /// document's code page is read as Latin-1 for <c>\'hh</c> escapes, and headings and tables are
    /// left as their text.
    /// </summary>
    public static IReadOnlyList<DocumentPart> ReadRtf(string rtf)
    {
        var text = RtfToText(rtf);
        return string.IsNullOrWhiteSpace(text) ? [] : [new DocumentPart(text.Trim(), null)];
    }

    /// <summary>Turns RTF source into its document text.</summary>
    public static string RtfToText(string rtf)
    {
        var text = new StringBuilder();
        var groups = new Stack<RtfGroup>();
        var group = new RtfGroup();
        var i = 0;

        while (i < rtf.Length)
        {
            var c = rtf[i];

            if (c == '{')
            {
                groups.Push(group);
                group = group.Nested();
                i++;
                continue;
            }

            if (c == '}')
            {
                if (groups.Count > 0)
                {
                    group = groups.Pop();
                }

                i++;
                continue;
            }

            if (c != '\\')
            {
                // Source line breaks are just layout; \par and \line make document lines.
                if (c is not ('\r' or '\n'))
                {
                    if (!group.Skip)
                    {
                        if (group.SkipNext > 0)
                        {
                            group.SkipNext--;
                        }
                        else
                        {
                            text.Append(c);
                        }
                    }
                }

                i++;
                continue;
            }

            // A control symbol: two characters, except \'hh which is a four-character hex byte.
            if (i + 1 >= rtf.Length)
            {
                break;
            }

            var symbol = rtf[i + 1];
            if (symbol == '\'')
            {
                var hex = i + 3 < rtf.Length ? rtf.Substring(i + 2, 2) : string.Empty;
                if (!group.Skip)
                {
                    if (group.SkipNext > 0)
                    {
                        group.SkipNext--;
                    }
                    else if (byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexByte))
                    {
                        // Latin-1 for the first version; other \ansicpgN code pages can wait.
                        text.Append((char)hexByte);
                    }
                }

                i += 4;
                continue;
            }

            if (symbol is '{' or '}' or '\\')
            {
                if (!group.Skip)
                {
                    if (group.SkipNext > 0)
                    {
                        group.SkipNext--;
                    }
                    else
                    {
                        text.Append(symbol);
                    }
                }

                i += 2;
                continue;
            }

            if (symbol == '*')
            {
                // An ignorable destination: everything up to the group's closing brace is skipped.
                group.Skip = true;
                i += 2;
                continue;
            }

            if (!char.IsAsciiLetter(symbol))
            {
                // \~ (non-breaking space), \- (optional hyphen) and friends: one character each.
                if (!group.Skip && group.SkipNext == 0 && symbol == '~')
                {
                    text.Append(' ');
                }

                i += 2;
                continue;
            }

            // A control word: letters, an optional signed parameter, then one optional space.
            var start = i + 1;
            var end = start;
            while (end < rtf.Length && char.IsAsciiLetter(rtf[end]))
            {
                end++;
            }

            var word = rtf[start..end].ToLowerInvariant();
            var parameterStart = end;
            if (end < rtf.Length && (rtf[end] == '-' || char.IsAsciiDigit(rtf[end])))
            {
                end++;
                while (end < rtf.Length && char.IsAsciiDigit(rtf[end]))
                {
                    end++;
                }
            }

            int? parameter = end > parameterStart
                && int.TryParse(rtf[parameterStart..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
            if (end < rtf.Length && rtf[end] == ' ')
            {
                end++;
            }

            i = end;

            if (RtfDestinations.Contains(word))
            {
                group.Skip = true;
                continue;
            }

            if (group.Skip)
            {
                continue;
            }

            switch (word)
            {
                case "par" or "line":
                    text.Append('\n');
                    break;
                case "tab":
                    text.Append('\t');
                    break;
                case "uc":
                    group.Uc = parameter ?? 1;
                    break;
                case "u" when parameter is { } code:
                    text.Append((char)(code < 0 ? code + 65536 : code));
                    group.SkipNext = group.Uc;
                    break;
            }
        }

        return text.ToString();
    }

    // Destinations that hold no document text: fonts, colours, styles, metadata, pictures, and
    // anything marked with \* (the caller skips that one directly).
    private static readonly HashSet<string> RtfDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer",
        "headerl", "headerr", "headerf", "footerl", "footerr", "footerf", "listtable",
        "listoverridetable", "rsidtbl", "generator", "xmlnstbl", "latentstyles", "datastore",
        "themedata", "colorschememapping", "filetbl", "revtbl",
    };

    // What a group inherits, and what it can change: the destination it skips, the \uc count,
    // and how many fallback characters a just-read \uN still has to swallow.
    private sealed class RtfGroup
    {
        public bool Skip { get; set; }
        public int Uc { get; set; } = 1;
        public int SkipNext { get; set; }

        public RtfGroup Nested() => new() { Skip = Skip, Uc = Uc, SkipNext = SkipNext };
    }
}
