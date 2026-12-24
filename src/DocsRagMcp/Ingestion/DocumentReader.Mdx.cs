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
        string? mdxBlock = null;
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
            else if (mdxBlock is not null
                && trimmed.StartsWith(mdxBlock, StringComparison.Ordinal)
                && trimmed.TrimEnd().AsSpan().Trim(mdxBlock[0]).IsEmpty)
            {
                mdxBlock = null;
                continue;
            }
            else if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var length = trimmed.Length - trimmed.AsSpan().TrimStart(trimmed[0]).Length;

                // Docusaurus wraps MDX in an mdx-code-block fence so translation tools leave it
                // alone. Its content is rendered, not shown as code, so it is read as MDX.
                if (mdxBlock is null && trimmed[length..].Trim() == "mdx-code-block")
                {
                    mdxBlock = trimmed[..length];
                    continue;
                }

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

            // Docusaurus gives headings their id as a comment: ## Deploy {/* #deploy */}
            clean.Append(trimmed.StartsWith('#') ? InlineMdxComment().Replace(line, string.Empty) : line).Append('\n');
        }

        return SplitMarkdown(clean.ToString());
    }

    private static bool IsMdxComment(string line) =>
        line.StartsWith("{/*", StringComparison.Ordinal)
        && line.EndsWith("*/}", StringComparison.Ordinal)
        && line.IndexOf("*/}", StringComparison.Ordinal) == line.Length - 3;

    [GeneratedRegex(@"\s*\{/\*.*?\*/\}")]
    private static partial Regex InlineMdxComment();

    [GeneratedRegex("""^(?:import|export)(?:\s|$|[{'"*])""")]
    private static partial Regex MdxModuleDeclaration();

    // Only whole-line, uppercase component tags; quoted attributes can contain >, while inline
    // component text and multi-line/nested expressions are left untouched.
    [GeneratedRegex("""^</[A-Z][\w.:-]*\s*>$|^<[A-Z][\w.:-]*(?<attribute>\s+(?:[A-Za-z_:][\w.:-]*(?:\s*=\s*(?:"[^"]*"|'[^']*'|\{[^{}]*\}))?|\{[^{}]*\}))*\s*/?>$""")]
    private static partial Regex MdxComponentTag();

    [GeneratedRegex("""^(?:label|title)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)')$""")]
    private static partial Regex MdxDisplayAttribute();
}
