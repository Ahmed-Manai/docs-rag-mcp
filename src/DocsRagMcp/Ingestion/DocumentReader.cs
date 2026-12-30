using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;

namespace DocsRagMcp.Ingestion;

/// <summary>A piece of a document, with a readable location such as a Markdown heading or a PDF page.</summary>
/// <param name="Text">The part's text.</param>
/// <param name="Location">Where the part is in its file, such as a heading, slide or sheet.</param>
/// <param name="RepeatedHeader">
/// For a table read one row per line, its first line (the column names). It is repeated at
/// the top of every chunk of the part, so rows far down a sheet keep their meaning.
/// </param>
/// <param name="EmbeddedLocation">
/// The location embedded with the text, when it isn't <paramref name="Location"/>. A PDF page shows
/// its section name but embeds only its page number.
/// </param>
public sealed record DocumentPart(string Text, string? Location, string? RepeatedHeader = null, string? EmbeddedLocation = null);

/// <summary>Turns supported documents into text parts that keep track of where they came from.</summary>
public static partial class DocumentReader
{
    private static readonly HashSet<string> MarkdownExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".md", ".markdown", ".mdx" };

    private static readonly HashSet<string> PlainTextExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".txt" };

    private static readonly HashSet<string> RestructuredTextExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".rst" };

    private static readonly HashSet<string> AsciiDocExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".adoc" };

    private static readonly HashSet<string> OrgExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".org" };

    private static readonly HashSet<string> HtmlExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".html", ".htm" };

    private static readonly HashSet<string> LatexExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".tex" };

    private static readonly HashSet<string> WebVttExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".vtt" };

    private static readonly HashSet<string> SrtExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".srt" };

    /// <summary>
    /// Formats whose reader changed in a way that changes the passages of files that were already
    /// indexed. Raise a format's number when its reader changes like that: files of that format
    /// indexed with an older reader are then read again on the next index or sync, even when the
    /// file itself is unchanged. Formats that aren't listed are at version 1.
    /// </summary>
    private static readonly Dictionary<string, int> ReaderVersions = new(StringComparer.OrdinalIgnoreCase)
    {
        // 0.25.0 names PDF pages after their section, from the bookmarks. 0.27.0 names a page
        // that starts with a new section after that section instead of the one before. 0.28.0 puts
        // blank lines between paragraphs and the spaces missing in tightly justified lines. 0.29.1
        // keeps letter-spaced words with kerned pairs whole. 0.29.3 embeds a page's number without
        // its section name. Repeated running headers no longer prevent a page being named after its
        // section.
        [".pdf"] = 7,
        // 0.30.0 leaves citations, references and layout-only lines out of LaTeX passages.
        [".tex"] = 2,
        // Underlined Markdown headings now start a section, including in MDX and notebooks.
        [".md"] = 2,
        [".markdown"] = 2,
        [".mdx"] = 2,
        [".ipynb"] = 2,
        // Preserve soft line breaks in PowerPoint paragraphs, including titles and speaker notes.
        // Word, PowerPoint and OpenDocument tables keep line breaks within cells on the same row.
        [".pptx"] = 3,
        [".docx"] = 2,
        [".odt"] = 2,
        [".odp"] = 2,
    };

    /// <summary>The version of the reader for this file's format, 1 unless it changed since.</summary>
    public static int ReaderVersion(string path) =>
        ReaderVersions.TryGetValue(Path.GetExtension(path), out var version) ? version : 1;

    public static IReadOnlyCollection<string> SupportedExtensions { get; } =
        [.. MarkdownExtensions, .. PlainTextExtensions, .. RestructuredTextExtensions, .. AsciiDocExtensions, .. OrgExtensions, .. HtmlExtensions, .. LatexExtensions, .. WebVttExtensions, .. SrtExtensions, ".docx", ".odt", ".ods", ".odp", ".epub", ".ipynb", ".pptx", ".xlsx", ".csv", ".tsv", ".pdf", ".rtf"];

    public static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        // Word keeps a "~$name.docx" lock file next to an open document. It is hidden on Windows,
        // but not on macOS or Linux, and it is not a document.
        && !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal);

    public static IReadOnlyList<DocumentPart> Read(string path)
    {
        var extension = Path.GetExtension(path);

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return ReadPdf(path);
        }

        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadWord(stream);
        }

        if (extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadPowerPoint(stream);
        }

        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadExcel(stream);
        }

        if (extension.Equals(".odt", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadOdt(stream);
        }

        if (extension.Equals(".odp", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadOdp(stream);
        }

        if (extension.Equals(".ods", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadOds(stream);
        }

        if (extension.Equals(".epub", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadEpub(stream);
        }

        if (extension.Equals(".ipynb", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ReadNotebook(stream);
        }

        if (extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            return ReadRtf(File.ReadAllText(path));
        }

        if (HtmlExtensions.Contains(extension))
        {
            // Parsed from the stream, so the page's <meta charset> is respected.
            using var stream = File.OpenRead(path);
            return SplitHtml(new HtmlParser().ParseDocument(stream));
        }

        var text = File.ReadAllText(path);
        if (extension.Equals(".tsv", StringComparison.OrdinalIgnoreCase))
        {
            return SplitCsv(text, '\t');
        }

        if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            return SplitCsv(text, DetectCsvSeparator(text));
        }

        if (RestructuredTextExtensions.Contains(extension))
        {
            return SplitRestructuredText(text);
        }

        if (AsciiDocExtensions.Contains(extension))
        {
            return SplitAsciiDoc(text);
        }

        if (OrgExtensions.Contains(extension))
        {
            return SplitOrg(text);
        }

        if (LatexExtensions.Contains(extension))
        {
            return SplitLatex(text);
        }

        if (WebVttExtensions.Contains(extension))
        {
            return SplitWebVtt(text);
        }

        if (SrtExtensions.Contains(extension))
        {
            return SplitSrt(text);
        }

        if (extension.Equals(".mdx", StringComparison.OrdinalIgnoreCase))
        {
            return SplitMdx(text);
        }

        return MarkdownExtensions.Contains(extension)
            ? SplitMarkdown(text)
            : string.IsNullOrWhiteSpace(text) ? [] : [new DocumentPart(text.Trim(), null)];
    }

    /// <summary>
    /// Splits Markdown at its headings, so each part knows which section it belongs to.
    /// Lines that look like headings inside code blocks are left alone. YAML front matter is left
    /// out; its title, if it has one, names the text before the first heading.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitMarkdown(string markdown)
    {
        var parts = new List<DocumentPart>();
        var current = new StringBuilder();
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var start = FindFrontMatterEnd(lines, out var heading);
        string? fence = null;
        var setextHeading = false;
        var underline = -1;

        for (var i = start; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (fence is not null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal)
                    && trimmed.TrimEnd().AsSpan().Trim(fence[0]).IsEmpty)
                {
                    fence = null;
                }
            }
            else if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var length = trimmed.Length - trimmed.AsSpan().TrimStart(trimmed[0]).Length;
                fence = trimmed[..length];
            }
            else if (TryParseHeading(trimmed, out var title))
            {
                Flush();
                heading = title;
            }
            else if (i + 1 < lines.Length && StartsParagraph(i) && TryParseSetextHeading(line, lines[i + 1], out title))
            {
                // The title precedes its underline, so start the section before either line.
                Flush();
                heading = title;
                setextHeading = true;
                current.Append(line).Append('\n');
                line = lines[++i];
                underline = i;
            }

            current.Append(line).Append('\n');
        }

        Flush();
        return parts;

        // A title has to start its paragraph: a line under text, HTML or a list item is a thematic break or text.
        bool StartsParagraph(int index) =>
            index == start
            || index - 1 == underline
            || string.IsNullOrWhiteSpace(lines[index - 1])
            || TryParseHeading(lines[index - 1].TrimStart(), out _);

        void Flush()
        {
            var text = current.ToString().Trim();
            current.Clear();

            // A heading directly followed by another heading carries no content of its own.
            var firstBreak = text.IndexOf('\n');
            var isHeadingOnly = firstBreak < 0
                ? TryParseHeading(text, out _)
                : setextHeading && text.IndexOf('\n', firstBreak + 1) < 0;
            setextHeading = false;
            if (text.Length > 0 && !isHeadingOnly)
            {
                parts.Add(new DocumentPart(text, heading));
            }
        }
    }

    /// <summary>Splits Org notes at the first three heading levels, outside source and example blocks.</summary>
    public static IReadOnlyList<DocumentPart> SplitOrg(string org)
    {
        var parts = new List<DocumentPart>();
        var body = new StringBuilder();
        string? heading = null;
        string? documentTitle = null;
        string? endBlock = null;
        foreach (var line in org.ReplaceLineEndings("\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (endBlock is not null)
            {
                if (trimmed.Equals(endBlock, StringComparison.OrdinalIgnoreCase))
                {
                    endBlock = null;
                    continue;
                }
            }
            else if (OrgBlockStart().Match(trimmed) is { Success: true } block)
            {
                endBlock = "#+END_" + block.Groups[1].Value;
                continue;
            }
            else if (OrgKeyword().IsMatch(trimmed))
            {
                if (heading is null && trimmed.StartsWith("#+TITLE:", StringComparison.OrdinalIgnoreCase))
                {
                    documentTitle = trimmed[8..].Trim();
                }
                continue;
            }
            else if (OrgHeading().Match(line) is { Success: true } match)
            {
                Flush();
                heading = match.Groups["title"].Value;
                continue;
            }

            body.Append(line).Append('\n');
        }

        Flush();
        return parts;

        void Flush()
        {
            var text = body.ToString().Trim();
            body.Clear();
            if (text.Length > 0)
            {
                parts.Add(new DocumentPart(heading is null ? text : heading + "\n" + text, heading ?? documentTitle));
            }
        }
    }

    [GeneratedRegex(@"^#\+BEGIN_(SRC|EXAMPLE)(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OrgBlockStart();

    [GeneratedRegex(@"^#\+[\w-]+:")]
    private static partial Regex OrgKeyword();

    [GeneratedRegex(@"^\*{1,3} +(?:(?:TODO|DONE) +)?(?:\[#[A-Za-z0-9]\] +)?(?<title>\S.*?)" +
        @"(?:\s+:[\w@#%:]+:)?\s*$")]
    private static partial Regex OrgHeading();

    /// <summary>
    /// Splits LaTeX at its sectioning commands, the way Markdown files are split. Only
    /// <c>\chapter</c> and <c>\section</c> to <c>\subsubsection</c> (starred or not) split;
    /// deeper ones stay as text. Comments are removed (<c>\%</c> is a percent sign), text
    /// outside <c>\begin{document}</c>...<c>\end{document}</c> is ignored, and a document
    /// title names the text before the first heading. A file without
    /// <c>\begin{document}</c> (a chapter pulled in with <c>\input</c>) is read whole.
    /// Citation and reference commands and layout-only lines are left out of passages;
    /// formatting keeps its text and math keeps its source.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitLatex(string latex)
    {
        var lines = latex.ReplaceLineEndings("\n").Split('\n')
            .Select(StripLatexComment).ToArray();

        var begin = Array.FindIndex(lines, line => line.Contains("\\begin{document}", StringComparison.Ordinal));
        var end = begin >= 0
            ? Array.FindIndex(lines, begin, line => line.Contains("\\end{document}", StringComparison.Ordinal))
            : -1;
        var body = begin >= 0 ? lines[(begin + 1)..(end >= 0 ? end : lines.Length)] : lines;
        var documentTitle = LatexTitle(string.Join("\n", begin >= 0 ? lines[..begin] : lines));

        var parts = new List<DocumentPart>();
        var current = new StringBuilder();
        string? heading = null;
        var hasBody = false;

        foreach (var line in body)
        {
            if (LatexHeading(line, out var after) is { } title)
            {
                Flush();
                heading = title;
                hasBody = false;
                // "\subsection{Optimizer} We used Adam..." keeps its text.
                if (after.Trim().Length > 0)
                {
                    hasBody = true;
                    current.Append(after.Trim()).Append('\n');
                }

                continue;
            }

            // Renders the title, which is already this part's location.
            if (line.Trim() == "\\maketitle") continue;

            if (line.Trim().Length > 0)
            {
                hasBody = true;
            }

            current.Append(line).Append('\n');
        }

        Flush();
        return parts;

        void Flush()
        {
            var text = CleanLatexPassage(current.ToString()).Trim();
            current.Clear();
            if (text.Length > 0 && hasBody)
            {
                parts.Add(new DocumentPart(heading is null ? text : heading + "\n" + text, heading ?? documentTitle));
            }
        }
    }

    // Only known commands are changed. In particular, math keeps its source, including
    // commands such as \label and \textbf that would otherwise be cleaned out of prose.
    private static string CleanLatexPassage(string text)
    {
        var result = new StringBuilder(text.Length);
        var formattingEnds = new Stack<int>();
        string? mathEnd = null;

        for (var i = 0; i < text.Length;)
        {
            if (formattingEnds.TryPeek(out var end) && i == end)
            {
                formattingEnds.Pop();
                i++;
                continue;
            }

            var limit = formattingEnds.TryPeek(out end) ? end : text.Length;
            var rest = text.AsSpan(i, limit - i);
            if (mathEnd is not null)
            {
                if (rest.StartsWith(mathEnd, StringComparison.Ordinal))
                {
                    result.Append(mathEnd);
                    i += mathEnd.Length;
                    mathEnd = null;
                }
                else
                {
                    // Skip escaped symbols as a pair, so \$ doesn't end inline math.
                    var count = rest[0] == '\\' && rest.Length > 1 && !char.IsAsciiLetter(rest[1]) ? 2 : 1;
                    result.Append(rest[..count]);
                    i += count;
                }

                continue;
            }

            if (rest[0] == '$')
            {
                mathEnd = rest.StartsWith("$$", StringComparison.Ordinal) ? "$$" : "$";
                result.Append(mathEnd);
                i += mathEnd.Length;
                continue;
            }

            if (rest[0] != '\\' || rest.Length == 1)
            {
                result.Append(rest[0]);
                i++;
                continue;
            }

            var commandLength = 1;
            while (commandLength < rest.Length && char.IsAsciiLetter(rest[commandLength])) commandLength++;
            if (commandLength == 1)
            {
                // A control symbol (including escaped backslashes) isn't a named command.
                mathEnd = rest[1] switch { '(' => "\\)", '[' => "\\]", _ => null };
                result.Append(rest[..2]);
                i += 2;
                continue;
            }

            var command = rest[1..commandLength];
            var remove = command is "cite" or "citep" or "citet" or "ref" or "eqref" or "label" or "includegraphics";
            var unwrap = command is "emph" or "textbf" or "textit" or "texttt" or "caption" or "footnote";
            var layout = command is "begin" or "end" or "vspace";
            var commandEnd = commandLength;
            if ((remove || unwrap || layout) &&
                TryLatexArgument(rest, commandLength, out var start, out var close))
            {
                commandEnd = close + 1;
                if (command is "begin")
                {
                    var environment = rest[start..close];
                    var name = environment.EndsWith("*", StringComparison.Ordinal) ? environment[..^1] : environment;
                    if (name is "math" or "displaymath" or "equation" or "eqnarray" or "align" or "alignat" or
                        "flalign" or "gather" or "multline" or "split" or "aligned" or "gathered" or "cases" or "array")
                    {
                        mathEnd = "\\end{" + environment.ToString() + "}";
                        result.Append(rest[..commandEnd]);
                        i += commandEnd;
                        continue;
                    }

                    // A figure/table placement option belongs to its layout-only opening line.
                    var afterGroup = rest[commandEnd..];
                    while (!afterGroup.IsEmpty && afterGroup[0] is ' ' or '\t') afterGroup = afterGroup[1..];
                    if (afterGroup.StartsWith("[", StringComparison.Ordinal))
                    {
                        var optionEnd = LatexOptionalEnd(afterGroup);
                        if (optionEnd >= 0) commandEnd = rest.Length - afterGroup.Length + optionEnd + 1;
                    }
                }

                if (remove || layout)
                {
                    if (TryDropLatexLine(text, i, i + commandEnd, limit, result, out var next))
                    {
                        i = next;
                        continue;
                    }

                    if (remove)
                    {
                        while (result.Length > 0 && result[^1] is ' ' or '\t' or '~') result.Length--;
                        i += commandEnd;
                        continue;
                    }
                }

                if (unwrap)
                {
                    // Enter the argument and process its commands as well. Remember the closing
                    // brace rather than recursively cleaning nested formatting groups.
                    formattingEnds.Push(i + close);
                    i += start;
                    continue;
                }
            }
            else if (command is "centering" or "hline" or "toprule" or "midrule" or "bottomrule")
            {
                if (TryDropLatexLine(text, i, i + commandLength, limit, result, out var next))
                {
                    i = next;
                    continue;
                }
            }

            // Unknown commands and incomplete arguments remain text. Do not accidentally match
            // a prefix such as \cite in \citeauthor or consume an unbalanced group.
            result.Append(rest[..commandLength]);
            i += commandLength;
        }

        return result.ToString();
    }

    // Read a required argument, skipping whitespace, a star and any optional arguments.
    // start is just after the opening brace; close is the closing brace.
    private static bool TryLatexArgument(ReadOnlySpan<char> text, int commandLength, out int start, out int close)
    {
        var rest = text[commandLength..].TrimStart();
        if (rest.StartsWith("*", StringComparison.Ordinal)) rest = rest[1..].TrimStart();
        while (rest.StartsWith("[", StringComparison.Ordinal))
        {
            var end = LatexOptionalEnd(rest);
            if (end < 0) break;
            rest = rest[(end + 1)..].TrimStart();
        }

        if (TryLatexGroupEnd(rest, out var groupEnd))
        {
            var offset = text.Length - rest.Length;
            start = offset + 1;
            close = offset + groupEnd;
            return true;
        }

        start = close = 0;
        return false;
    }

    // Remove the command's whole line only when it contains nothing else. Preserve
    // existing paragraph breaks and avoid leaving an empty line for each dropped command.
    private static bool TryDropLatexLine(string text, int start, int end, int limit, StringBuilder result, out int next)
    {
        next = end;
        var lineStart = text.LastIndexOf('\n', start) + 1;
        if (!text.AsSpan(lineStart, start - lineStart).Trim().IsEmpty) return false;

        while (next < limit && text[next] is ' ' or '\t') next++;
        if (next < limit && text[next] != '\n') return false;

        while (result.Length > 0 && result[^1] is ' ' or '\t') result.Length--;
        if (next < limit) next++;
        return true;
    }

    /// <summary>Cuts a LaTeX comment: an unescaped <c>%</c> to the end of the line.</summary>
    private static string StripLatexComment(string line)
    {
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != '%') continue;
            var backslashes = 0;
            for (var j = i - 1; j >= 0 && line[j] == '\\'; j--) backslashes++;
            // \% is a percent sign; \\% is a line break followed by a comment.
            if (backslashes % 2 == 0) return line[..i];
        }

        return line;
    }

    private static readonly string[] LatexHeadingCommands = ["chapter", "section", "subsection", "subsubsection"];

    /// <summary>
    /// The title of a sectioning command on this line, or null, and the rest of the line after
    /// it. A short title for the table of contents (<c>\section[Short]{Long}</c>) is skipped.
    /// </summary>
    private static string? LatexHeading(string line, out string after)
    {
        after = string.Empty;
        var text = line.TrimStart();
        foreach (var command in LatexHeadingCommands)
        {
            var prefix = "\\" + command;
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;

            var rest = text[prefix.Length..].TrimStart();
            if (rest.StartsWith('*')) rest = rest[1..].TrimStart();
            if (rest.StartsWith('['))
            {
                var close = LatexOptionalEnd(rest);
                if (close < 0) continue;
                rest = rest[(close + 1)..].TrimStart();
            }

            if (rest.StartsWith('{') && TryLatexGroup(rest, out var title) && title.Trim().Length > 0)
            {
                after = rest[(title.Length + 2)..];
                return title.Trim();
            }
        }

        return null;
    }

    /// <summary>The index of the <c>]</c> closing a <c>[...]</c> at the start of the text, or -1.</summary>
    private static int LatexOptionalEnd(ReadOnlySpan<char> text)
    {
        var braces = 0;
        for (var i = 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '{')
            {
                braces++;
            }
            else if (text[i] == '}')
            {
                braces--;
            }
            else if (text[i] == ']' && braces == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The argument of the first <c>\title{...}</c> in the text, or null.</summary>
    private static string? LatexTitle(string text)
    {
        var index = text.IndexOf("\\title", StringComparison.Ordinal);
        while (index >= 0)
        {
            var after = text[(index + "\\title".Length)..];
            // \titleformat and \titlerule are different commands.
            if (after.Length == 0 || !char.IsLetter(after[0]))
            {
                var brace = after.IndexOf('{');
                return brace >= 0 && TryLatexGroup(after[brace..], out var title) && title.Trim().Length > 0
                    ? title.Trim()
                    : null;
            }

            index = text.IndexOf("\\title", index + 1, StringComparison.Ordinal);
        }

        return null;
    }

    /// <summary>
    /// The content of a <c>{...}</c> group at the start of the text, with nested braces
    /// balanced. Escaped braces (<c>\{</c>, <c>\}</c>) do not count.
    /// </summary>
    private static bool TryLatexGroup(string text, out string content)
    {
        if (TryLatexGroupEnd(text, out var end))
        {
            content = text[1..end];
            return true;
        }

        content = string.Empty;
        return false;
    }

    private static bool TryLatexGroupEnd(ReadOnlySpan<char> text, out int end)
    {
        end = 0;
        if (text.Length == 0 || text[0] != '{') return false;

        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '{' or '}' or '\\')
            {
                i++;
                continue;
            }

            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && --depth == 0)
            {
                end = i;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Splits AsciiDoc at its headings, the way Markdown files are split. Only the first three
    /// heading levels (<c>=</c>, <c>==</c>, <c>===</c>) split; deeper ones stay as text. Lines
    /// inside <c>----</c> (listing) and <c>....</c> (literal) blocks are not headings. A block
    /// ends only at the delimiter that opened it, so a literal block can contain a <c>----</c> line.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitAsciiDoc(string asciidoc)
    {
        var parts = new List<DocumentPart>();
        var current = new StringBuilder();
        var lines = asciidoc.ReplaceLineEndings("\n").Split('\n');
        string? heading = null;
        var hasBody = false;
        string? openBlock = null;

        foreach (var line in lines)
        {
            var trimmed = line.TrimEnd();

            if (trimmed is "----" or "...." && (openBlock is null || openBlock == trimmed))
            {
                openBlock = openBlock is null ? trimmed : null;
            }
            else if (openBlock is null && TryParseAsciiDocHeading(line, out var title))
            {
                Flush();
                heading = title;
                hasBody = false;
            }
            else if (line.Trim().Length > 0)
            {
                // Blank lines carry no content: a heading followed only by blank lines
                // and another heading is skipped, the way Markdown does it.
                hasBody = true;
            }

            current.Append(line).Append('\n');
        }

        Flush();
        return parts;

        void Flush()
        {
            var text = current.ToString().Trim();
            current.Clear();

            // A heading directly followed by another heading carries no content of its own.
            if (text.Length > 0 && hasBody)
            {
                parts.Add(new DocumentPart(text, heading));
            }
        }
    }

    private static bool TryParseAsciiDocHeading(string line, out string title)
    {
        var level = 0;
        while (level < line.Length && line[level] == '=')
        {
            level++;
        }

        if (level is >= 1 and <= 3 && level < line.Length && line[level] == ' ')
        {
            title = line[(level + 1)..].Trim();
            return title.Length > 0;
        }

        title = string.Empty;
        return false;
    }

    /// <summary>
    /// Splits reStructuredText at its headings, the way Markdown files are split. A heading is a
    /// line of text underlined (and sometimes overlined) with a row of the same punctuation
    /// character, at least as long as the text. The level comes from the order in which the
    /// underline styles first appear in the file; only the first three levels split.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitRestructuredText(string rst)
    {
        var parts = new List<DocumentPart>();
        var current = new StringBuilder();
        var lines = rst.ReplaceLineEndings("\n").Split('\n');
        string? heading = null;
        var hasBody = false;
        var styles = new List<char>();

        var i = 0;
        while (i < lines.Length)
        {
            // An overlined heading takes three lines; the underline-only form takes two. Check
            // the overlined form first so its overline is not left behind as body text.
            if (i + 2 < lines.Length
                && TryParseRstHeading(lines[i + 1], lines[i], lines[i + 2], styles, out var overTitle, out var overLevel))
            {
                if (overLevel <= 3)
                {
                    Flush();
                    heading = overTitle;
                    hasBody = false;
                }
                else
                {
                    hasBody = true;
                }

                current.Append(lines[i]).Append('\n');
                current.Append(lines[i + 1]).Append('\n');
                current.Append(lines[i + 2]).Append('\n');
                i += 3;
                continue;
            }

            if (i + 1 < lines.Length
                && TryParseRstHeading(lines[i], null, lines[i + 1], styles, out var title, out var level))
            {
                if (level <= 3)
                {
                    Flush();
                    heading = title;
                    hasBody = false;
                }
                else
                {
                    hasBody = true;
                }

                current.Append(lines[i]).Append('\n');
                current.Append(lines[i + 1]).Append('\n');
                i += 2;
                continue;
            }

            if (lines[i].Trim().Length > 0)
            {
                // Blank lines carry no content: a heading followed only by blank lines
                // and another heading is skipped, the way Markdown does it.
                hasBody = true;
            }

            current.Append(lines[i]).Append('\n');
            i++;
        }

        Flush();
        return parts;

        void Flush()
        {
            var text = current.ToString().Trim();
            current.Clear();

            // A heading directly followed by another heading carries no content of its own.
            if (text.Length > 0 && hasBody)
            {
                parts.Add(new DocumentPart(text, heading));
            }
        }
    }

    private static bool TryParseRstHeading(string textLine, string? overline, string underline, List<char> styles, out string title, out int level)
    {
        title = string.Empty;
        level = 0;
        var text = textLine.Trim();
        if (text.Length == 0 || !text.Any(char.IsLetterOrDigit))
        {
            return false;
        }

        var adornment = underline.TrimEnd();
        if (adornment.Length < text.Length)
        {
            return false;
        }

        var mark = adornment[0];
        if (char.IsLetterOrDigit(mark) || char.IsWhiteSpace(mark) || adornment.Any(c => c != mark))
        {
            return false;
        }

        if (overline is not null)
        {
            var over = overline.TrimEnd();
            if (over.Length < text.Length || over.Any(c => c != mark))
            {
                return false;
            }
        }

        var index = styles.IndexOf(mark);
        if (index < 0)
        {
            styles.Add(mark);
            index = styles.Count - 1;
        }

        level = index + 1;
        title = text;
        return true;
    }

    /// <summary>
    /// Finds YAML front matter: a block that starts with a "---" line on the very first line of the
    /// file and ends with a "---" (or "...") line. Returns the number of lines it takes, 0 when
    /// there is none, and its title. A "---" line anywhere else is a horizontal rule and stays.
    /// </summary>
    private static int FindFrontMatterEnd(string[] lines, out string? title)
    {
        title = null;
        if (lines.Length == 0 || lines[0].TrimEnd() != "---")
        {
            return 0;
        }

        for (var end = 1; end < lines.Length; end++)
        {
            if (lines[end].TrimEnd() is not ("---" or "..."))
            {
                continue;
            }

            foreach (var line in lines.AsSpan(1, end - 1))
            {
                if (line.StartsWith("title:", StringComparison.Ordinal))
                {
                    var value = line["title:".Length..].Trim();
                    if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
                    {
                        value = value[1..^1].Trim();
                    }

                    // A block scalar ("title: |") spans several lines: not worth parsing YAML for.
                    title = value.Length > 0 && value[0] is not ('|' or '>') ? value : null;
                    break;
                }
            }

            return end + 1;
        }

        // No closing line: this is not front matter.
        return 0;
    }

    private static bool TryParseSetextHeading(string line, string underline, out string title)
    {
        title = string.Empty;
        // A blank, indented code line, list item, block quote or thematic break is not a title.
        // Fenced code and ATX headings are handled by SplitMarkdown before this look-ahead.
        var text = line.TrimStart(' ');
        if (line.Length - text.Length > 3 || text.Length == 0 || text.StartsWith('\t')
            || string.IsNullOrWhiteSpace(text) || SetextNonTitle().IsMatch(text))
        {
            return false;
        }

        var marker = underline.TrimStart(' ');
        if (underline.Length - marker.Length > 3)
        {
            return false;
        }

        marker = marker.TrimEnd();
        if (marker.Length == 0 || marker[0] is not ('=' or '-')
            || !marker.AsSpan().Trim(marker[0]).IsEmpty)
        {
            return false;
        }

        title = text.TrimEnd();
        return true;
    }

    [GeneratedRegex(@"^(?:[-+*](?:[ \t]|$)|[0-9]{1,9}[.)](?:[ \t]|$)|>|(?:[-*_][ \t]*){3,}$|=+$)")]
    private static partial Regex SetextNonTitle();

    private static bool TryParseHeading(string line, out string title)
    {
        var level = 0;
        while (level < line.Length && line[level] == '#')
        {
            level++;
        }

        if (level is >= 1 and <= 6 && level < line.Length && line[level] == ' ')
        {
            title = line[(level + 1)..].Trim().TrimEnd('#').Trim();
            return title.Length > 0;
        }

        title = string.Empty;
        return false;
    }

    /// <summary>
    /// Splits an HTML page at its h1 to h3 headings, like Markdown. When the page marks its content
    /// with a main element, only that is read. Scripts, styles, navigation and hidden elements are
    /// left out, and so are the page's own header and footer; a header or footer inside an article
    /// or main element is content and stays. The page title names the text before the first heading.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitHtml(string html, string? name = null) => SplitHtml(new HtmlParser().ParseDocument(html), name);

    private static IReadOnlyList<DocumentPart> SplitHtml(IDocument document, string? name = null)
    {
        var parts = new List<DocumentPart>();
        var current = new StringBuilder();
        var title = Collapse(name ?? document.Title ?? string.Empty);
        string? heading = title.Length > 0 ? title : null;

        if ((document.QuerySelector("main") ?? document.QuerySelector("[role=main]") ?? document.Body) is { } content)
        {
            Walk(content, preformatted: false);
        }

        Flush();
        return parts;

        void Walk(INode node, bool preformatted)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is IText text)
                {
                    if (preformatted)
                    {
                        current.Append(text.Data);
                    }
                    else
                    {
                        // No space at the start of a line, so lines only start with whitespace in code blocks.
                        var collapsed = Collapse(text.Data, keepEdges: true);
                        current.Append(current.Length == 0 || current[^1] == '\n' ? collapsed.TrimStart() : collapsed);
                    }

                    continue;
                }

                if (child is not IElement element || IsSkipped(element))
                {
                    continue;
                }

                switch (element.LocalName)
                {
                    case "h1" or "h2" or "h3":
                        var headingText = Collapse(element.TextContent);
                        if (headingText.Length > 0)
                        {
                            Flush();
                            heading = headingText;
                            current.Append(headingText).Append("\n\n");
                        }

                        break;
                    case "br":
                        current.Append('\n');
                        break;
                    case "li":
                        StartLine();
                        current.Append("- ");
                        Walk(element, preformatted);
                        current.Append('\n');
                        break;
                    case "tr":
                        // One row per line, cells joined like the Word, OpenDocument, PowerPoint and Excel
                        // readers write them. A cell's paragraphs stay on its row.
                        var cells = element.Children
                            .Where(cell => cell.LocalName is "td" or "th" && !IsSkipped(cell))
                            .Select(HtmlCellText)
                            .ToList();
                        if (cells.Any(cell => cell.Length > 0))
                        {
                            StartLine();
                            current.Append(string.Join(" | ", cells)).Append('\n');
                        }

                        break;
                    case "dt" or "dd":
                        StartLine();
                        Walk(element, preformatted);
                        current.Append('\n');
                        break;
                    case "td" or "th":
                        current.Append(' ');
                        Walk(element, preformatted);
                        current.Append(' ');
                        break;
                    case "pre":
                        current.Append("\n\n");
                        Walk(element, preformatted: true);
                        current.Append("\n\n");
                        break;
                    default:
                        var isBlock = BlockElements.Contains(element.LocalName);
                        if (isBlock)
                        {
                            current.Append("\n\n");
                        }

                        Walk(element, preformatted);
                        if (isBlock)
                        {
                            current.Append("\n\n");
                        }

                        break;
                }
            }
        }

        void StartLine()
        {
            if (current.Length > 0 && current[^1] != '\n')
            {
                current.Append('\n');
            }
        }

        void Flush()
        {
            var text = CleanUp(current.ToString());
            current.Clear();

            // A heading directly followed by another heading carries no content of its own.
            if (text.Length > 0 && text != heading)
            {
                parts.Add(new DocumentPart(text, heading));
            }
        }
    }

    // A table cell's text on one line: paragraphs and other blocks inside it are separated by a space,
    // and hidden elements are left out, as in the rest of the page.
    private static string HtmlCellText(IElement cell)
    {
        var text = new StringBuilder();
        Append(cell);
        return Collapse(text.ToString());

        void Append(INode node)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is IText textNode)
                {
                    text.Append(textNode.Data);
                }
                else if (child is IElement element && !IsSkipped(element))
                {
                    var separate = element.LocalName is "br" or "li" or "tr" or "td" or "th" || BlockElements.Contains(element.LocalName);
                    if (separate) text.Append(' ');
                    Append(element);
                    if (separate) text.Append(' ');
                }
            }
        }
    }

    private static readonly HashSet<string> SkippedElements =
        new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template", "svg", "nav", "iframe", "button" };

    private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "main", "aside", "header", "footer", "blockquote", "figure", "figcaption",
        "ul", "ol", "dl", "table", "h4", "h5", "h6", "hr", "address", "details", "summary",
    };

    private static readonly HashSet<string> SkippedRoles =
        new(StringComparer.OrdinalIgnoreCase) { "navigation", "banner", "contentinfo", "search" };

    private static bool IsSkipped(IElement element) =>
        SkippedElements.Contains(element.LocalName)
        || element.HasAttribute("hidden")
        || string.Equals(element.GetAttribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase)
        || (element.GetAttribute("role") is { } role && SkippedRoles.Contains(role))
        || (element.LocalName is "header" or "footer" && element.Closest("article, main") is null);

    /// <summary>Collapses runs of whitespace to one space, like a browser does.</summary>
    private static string Collapse(string text, bool keepEdges = false)
    {
        var collapsed = Whitespace().Replace(text, " ");
        return keepEdges ? collapsed : collapsed.Trim();
    }

    /// <summary>Trims the end of each line and keeps at most one empty line between paragraphs.</summary>
    private static string CleanUp(string text)
    {
        var lines = text.Split('\n').Select(line => line.TrimEnd());
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    /// <summary>
    /// The bookmarks that point to a page of the PDF, in page order. Untitled ones are left out,
    /// and a PDF whose outline can't be read keeps its text with plain page names.
    /// </summary>
    private static DocumentBookmarkNode[] PdfSections(PdfDocument document)
    {
        try
        {
            return document.TryGetBookmarks(out var bookmarks)
                ? bookmarks.GetNodes().OfType<DocumentBookmarkNode>()
                    .Where(node => !string.IsNullOrWhiteSpace(node.Title))
                    .OrderBy(node => node.PageNumber)
                    .ToArray()
                : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private sealed record PdfHeaderLine(int PageNumber, string Text, double Height, Word[] Words);

    // Running headers sit in the upper margin, not in the repeated body of the text.
    private const double PdfHeaderTopFraction = 0.15;
    private const double PdfHeaderHeightTolerance = 2;

    private static IEnumerable<PdfHeaderLine> PdfHeaderLines(Page page)
    {
        var words = page.GetWords()
            .Where(word => page.Height - word.BoundingBox.Bottom <= page.Height * PdfHeaderTopFraction)
            .OrderByDescending(word => word.BoundingBox.Bottom)
            .ToArray();
        for (var first = 0; first < words.Length;)
        {
            var bottom = words[first].BoundingBox.Bottom;
            var last = first + 1;
            while (last < words.Length && bottom - words[last].BoundingBox.Bottom <= PdfHeaderHeightTolerance)
            {
                last++;
            }

            var line = words[first..last].OrderBy(word => word.BoundingBox.Left).ToArray();
            yield return new PdfHeaderLine(page.Number, string.Join(' ', line.Select(word => word.Text)),
                page.Height - bottom, line);
            first = last;
        }
    }

    /// <summary>
    /// Lines in the upper margin with the same text at approximately the same height on at least
    /// 80% of the pages. Count distinct pages, and leave PDFs shorter than four pages alone.
    /// </summary>
    private static Dictionary<int, HashSet<(string Text, double Left, double Bottom)>> PdfRunningHeaders(PdfDocument document)
    {
        var result = new Dictionary<int, HashSet<(string Text, double Left, double Bottom)>>();
        if (document.NumberOfPages < 4)
        {
            return result;
        }

        var minimum = (int)Math.Ceiling(document.NumberOfPages * 0.8);
        foreach (var group in document.GetPages().SelectMany(PdfHeaderLines).GroupBy(line => line.Text))
        {
            var lines = group.OrderBy(line => line.Height).ToArray();
            if (lines.Length < minimum)
            {
                continue;
            }

            // Keep a sliding height window, counting a page only once even if it has two copies.
            var counts = new Dictionary<int, int>();
            var left = 0;
            var marked = -1;
            for (var right = 0; right < lines.Length; right++)
            {
                var page = lines[right].PageNumber;
                counts[page] = counts.GetValueOrDefault(page) + 1;
                while (lines[right].Height - lines[left].Height > PdfHeaderHeightTolerance)
                {
                    var earlierPage = lines[left++].PageNumber;
                    if (--counts[earlierPage] == 0)
                    {
                        counts.Remove(earlierPage);
                    }
                }

                if (counts.Count < minimum)
                {
                    continue;
                }

                for (var i = Math.Max(left, marked + 1); i <= right; i++)
                {
                    var line = lines[i];
                    if (!result.TryGetValue(line.PageNumber, out var words))
                    {
                        words = [];
                        result.Add(line.PageNumber, words);
                    }

                    foreach (var word in line.Words)
                    {
                        words.Add(PdfHeaderWord(word));
                    }
                }

                marked = right;
            }
        }

        return result;
    }

    private static (string Text, double Left, double Bottom) PdfHeaderWord(Word word) =>
        (word.Text, word.BoundingBox.Left, word.BoundingBox.Bottom);

    /// <summary>
    /// Whether the bookmark points to the top of its page, with no body text above it, so the page
    /// starts with that section instead of continuing the one before. Only bookmarks that point to
    /// a height on the page can tell. Repeated running headers don't count as body text.
    /// </summary>
    private static bool StartsPage(DocumentBookmarkNode bookmark, Page page,
        HashSet<(string Text, double Left, double Bottom)>? headerWords)
    {
        var destination = bookmark.Destination;
        if (destination.Type is not (ExplicitDestinationType.XyzCoordinates
                or ExplicitDestinationType.FitHorizontally
                or ExplicitDestinationType.FitBoundingBoxHorizontally
                or ExplicitDestinationType.FitRectangle)
            || destination.Coordinates.Top is not { } top)
        {
            return false;
        }

        return !page.GetWords().Any(word => word.BoundingBox.Bottom > top
            && !(headerWords?.Contains(PdfHeaderWord(word)) ?? false));
    }

    /// <summary>The text with line breaks and runs of spaces turned into single spaces.</summary>
    private static string OneLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static IReadOnlyList<DocumentPart> ReadPdf(string path)
    {
        using var document = PdfDocument.Open(path);
        var parts = new List<DocumentPart>();
        var sections = PdfSections(document);
        var headers = sections.Length > 1 ? PdfRunningHeaders(document) : [];
        var next = 0;
        DocumentBookmarkNode? previous = null;

        foreach (var page in document.GetPages())
        {
            // Carry the last section from an earlier page forward, unless a section starts at the
            // top of this page. Without an earlier section, the first bookmark on this page is used
            // (there may be several).
            while (next < sections.Length && sections[next].PageNumber < page.Number)
            {
                previous = sections[next++];
            }

            var firstOnPage = next < sections.Length && sections[next].PageNumber == page.Number ? sections[next] : null;
            var section = firstOnPage is not null && (previous is null || StartsPage(firstOnPage, page, headers.GetValueOrDefault(page.Number)))
                ? firstOnPage
                : previous;
            // The section name is shown, but only the page number is embedded. Since 0.28.0 splits a
            // page between paragraphs, embedding the name no longer ranks answers higher on the arXiv
            // evaluation, and a name carried over from an earlier page can make an unrelated passage
            // look closer to a question than it is.
            var location = section is null ? $"page {page.Number}" : $"{OneLine(section.Title)} (page {page.Number})";

            var text = PdfText.Read(page).Trim();
            if (text.Length > 0)
            {
                parts.Add(new DocumentPart(text, location, EmbeddedLocation: $"page {page.Number}"));
            }
        }

        return parts;
    }
}
