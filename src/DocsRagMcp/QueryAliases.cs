using System.Text;
using System.Text.RegularExpressions;

namespace DocsRagMcp;

/// <summary>
/// Words people use for things the documents call something else, read from a file like this one:
/// <code>
/// # what people say = what the documents say
/// middleware = filters
/// in-proc, in-process = in-memory transport
/// </code>
/// When a question contains a word or phrase from the left side, the words on the right side are
/// added to it before searching, so the embedding and the keyword search both see the documents' terms.
/// </summary>
public sealed class QueryAliases
{
    public const int MaxEntries = 1000;

    private readonly IReadOnlyList<(Regex Pattern, string Terms)> entries;

    private QueryAliases(IReadOnlyList<(Regex Pattern, string Terms)> entries) => this.entries = entries;

    public static QueryAliases None { get; } = new([]);

    public int Count => entries.Count;

    /// <summary>The documents' terms of every alias, each once.</summary>
    public IReadOnlyList<string> Terms => entries.Select(entry => entry.Terms).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Reads an alias file. Throws <see cref="DocsRagConfigurationException"/> when it can't be read or a line is invalid.</summary>
    public static QueryAliases Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DocsRagConfigurationException($"DOCSRAG_ALIASES: can't read '{path}': {e.Message}");
        }

        return Parse(text, path);
    }

    public static QueryAliases Parse(string text, string source)
    {
        ArgumentNullException.ThrowIfNull(text);

        var entries = new List<(Regex Pattern, string Terms)>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            var words = equals < 0
                ? []
                : line[..equals].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var terms = equals < 0 ? string.Empty : line[(equals + 1)..].Trim();
            if (words.Length == 0 || terms.Length == 0)
            {
                throw new DocsRagConfigurationException(
                    $"DOCSRAG_ALIASES: line {i + 1} of '{source}' should look like 'words people use = words in the documents', but was '{line}'.");
            }

            if (entries.Count == MaxEntries)
            {
                throw new DocsRagConfigurationException($"DOCSRAG_ALIASES: '{source}' has more than {MaxEntries} aliases.");
            }

            // Whole words or phrases only, so "filter" doesn't match inside "filterable". Any run of
            // spaces in a phrase matches any whitespace in the question.
            var alternatives = string.Join('|', words.Select(word => Regex.Escape(word).Replace("\\ ", "\\s+", StringComparison.Ordinal)));
            entries.Add((
                new Regex($@"(?<![\p{{L}}\p{{N}}])(?:{alternatives})(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                terms));
        }

        return new QueryAliases(entries);
    }

    /// <summary>
    /// Returns the question with the documents' terms added for every alias it contains, or the
    /// question itself when it contains none.
    /// </summary>
    public string Expand(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        StringBuilder? expanded = null;
        foreach (var (pattern, terms) in entries)
        {
            var current = expanded?.ToString() ?? query;
            if (pattern.IsMatch(query) && !current.Contains(terms, StringComparison.OrdinalIgnoreCase))
            {
                (expanded ??= new StringBuilder(query)).Append(' ').Append(terms);
            }
        }

        return expanded?.ToString() ?? query;
    }
}
