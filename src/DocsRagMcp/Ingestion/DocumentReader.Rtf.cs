using System.Globalization;
using System.Text;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    /// <summary>
    /// Reads Rich Text Format. RTF is plain text with control words: groups decide where text is,
    /// and escapes carry the characters. Only the first version of the format is handled - the
    /// document's code page is read as Windows-1252 by default for <c>\'hh</c> escapes (the
    /// format's default; other <c>\ansicpgN</c> pages are read as Latin-1), and headings are left
    /// as their text.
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
                        text.Append(DecodeAnsiByte(hexByte, group.CodePage));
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

            if (symbol is '\r' or '\n')
            {
                // "\" at the end of a source line is \par. macOS TextEdit ends every line this way.
                if (!group.Skip && group.SkipNext == 0)
                {
                    text.Append('\n');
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
                case "par" or "line" or "page" or "sect":
                    text.Append('\n');
                    break;
                case "tab":
                    text.Append('\t');
                    break;
                case "cell":
                    text.Append(" | ");
                    break;
                case "row":
                    // A row ends the line; the separator after its last cell is noise.
                    if (text.Length >= 3 && text[text.Length - 3] == ' ' && text[text.Length - 2] == '|' && text[text.Length - 1] == ' ')
                    {
                        text.Length -= 3;
                    }

                    text.Append('\n');
                    break;
                case "ansicpg":
                    group.CodePage = parameter ?? group.CodePage;
                    break;
                case "uc":
                    group.Uc = parameter ?? 1;
                    break;
                case "u" when parameter is { } code:
                    text.Append((char)(code < 0 ? code + 65536 : code));
                    group.SkipNext = group.Uc;
                    break;
                default:
                    if (RtfPunctuation.TryGetValue(word, out var punctuation))
                    {
                        text.Append(punctuation);
                    }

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

    // Word and WordPad write curly quotes and dashes as control words, not as escapes.
    private static readonly Dictionary<string, char> RtfPunctuation = new(StringComparer.Ordinal)
    {
        ["lquote"] = '\u2018',
        ["rquote"] = '\u2019',
        ["ldblquote"] = '\u201C',
        ["rdblquote"] = '\u201D',
        ["endash"] = '\u2013',
        ["emdash"] = '\u2014',
        ["bullet"] = '\u2022',
        ["enspace"] = ' ',
        ["emspace"] = ' ',
        ["qmspace"] = ' ',
    };

    /// <summary>
    /// The character of a <c>\'hh</c> byte. Windows-1252 is RTF's default, and its 0x80-0x9f
    /// range holds the curly quotes, dashes and ellipsis Word and TextEdit write; other code
    /// pages are read as Latin-1 for now.
    /// </summary>
    private static char DecodeAnsiByte(byte value, int codePage) =>
        codePage == 1252 ? Windows1252(value) : (char)value;

    private static char Windows1252(byte value) => value switch
    {
        0x80 => '\u20AC',
        0x82 => '\u201A',
        0x83 => '\u0192',
        0x84 => '\u201E',
        0x85 => '\u2026',
        0x86 => '\u2020',
        0x87 => '\u2021',
        0x88 => '\u02C6',
        0x89 => '\u2030',
        0x8A => '\u0160',
        0x8B => '\u2039',
        0x8C => '\u0152',
        0x8E => '\u017D',
        0x91 => '\u2018',
        0x92 => '\u2019',
        0x93 => '\u201C',
        0x94 => '\u201D',
        0x95 => '\u2022',
        0x96 => '\u2013',
        0x97 => '\u2014',
        0x98 => '\u02DC',
        0x99 => '\u2122',
        0x9A => '\u0161',
        0x9B => '\u203A',
        0x9C => '\u0153',
        0x9E => '\u017E',
        0x9F => '\u0178',
        // The five undefined slots, and every other byte, match Latin-1.
        _ => (char)value,
    };

    // What a group inherits, and what it can change: the destination it skips, the \uc count,
    // how many fallback characters a just-read \uN still has to swallow, and the code page for
    // \'hh escapes.
    private sealed class RtfGroup
    {
        public bool Skip { get; set; }
        public int Uc { get; set; } = 1;
        public int SkipNext { get; set; }
        public int CodePage { get; set; } = 1252;

        public RtfGroup Nested() => new() { Skip = Skip, Uc = Uc, SkipNext = SkipNext, CodePage = CodePage };
    }
}
