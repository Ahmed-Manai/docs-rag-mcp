using System.Text;
using System.Text.RegularExpressions;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    /// <summary>
    /// Leaves standalone MDX component syntax and module declarations out of the text, keeping
    /// readable tab labels, ordinary HTML, and fenced examples. Markdown handles the headings
    /// and front matter afterward.
    /// </summary>
    public static IReadOnlyList<DocumentPart> SplitMdx(string mdx)
    {
        var lines = mdx.ReplaceLineEndings("\n").Split('\n');
        var start = FindFrontMatterEnd(lines, out _);
        var clean = new StringBuilder();
        foreach (var line in lines.AsSpan(0, start))
        {
            // Do not interpret anything inside the YAML front matter as MDX.
            clean.Append(line).Append('\n');
        }

        string? fence = null;
        foreach (var line in lines.AsSpan(start))
        {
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
            else if (MdxModuleDeclaration().IsMatch(trimmed) || IsMdxComment(trimmed.TrimEnd()))
            {
                continue;
            }
            else if (MdxComponentTag().Match(trimmed.TrimEnd()) is { Success: true } tag)
            {
                foreach (Capture attribute in tag.Groups["attribute"].Captures)
                {
                    if (MdxDisplayAttribute().Match(attribute.Value.Trim()) is { Success: true } label)
                    {
                        clean.Append(label.Groups["value"].Value).Append('\n');
                    }
                }

                continue;
            }

            clean.Append(line).Append('\n');
        }

        return SplitMarkdown(clean.ToString());
    }

    private static bool IsMdxComment(string line) =>
        line.StartsWith("{/*", StringComparison.Ordinal)
        && line.EndsWith("*/}", StringComparison.Ordinal)
        && line.IndexOf("*/}", StringComparison.Ordinal) == line.Length - 3;

    [GeneratedRegex("""^(?:import|export)(?:\s|$|[{'"*])""")]
    private static partial Regex MdxModuleDeclaration();

    // Only whole-line, uppercase component tags; quoted attributes can contain >, while inline
    // component text and multi-line/nested expressions are left untouched.
    [GeneratedRegex("""^</[A-Z][\w.:-]*\s*>$|^<[A-Z][\w.:-]*(?<attribute>\s+(?:[A-Za-z_:][\w.:-]*(?:\s*=\s*(?:"[^"]*"|'[^']*'|\{[^{}]*\}))?|\{[^{}]*\}))*\s*/?>$""")]
    private static partial Regex MdxComponentTag();

    [GeneratedRegex("""^(?:label|title)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)')$""")]
    private static partial Regex MdxDisplayAttribute();
}
