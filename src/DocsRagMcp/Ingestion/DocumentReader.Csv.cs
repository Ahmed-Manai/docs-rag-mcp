using Microsoft.VisualBasic.FileIO;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    /// <summary>Reads a delimited table as one document part, with one record per line.</summary>
    public static IReadOnlyList<DocumentPart> SplitCsv(string text, char separator)
    {
        using var reader = new StringReader(text);
        using var parser = new TextFieldParser(reader);
        parser.SetDelimiters(separator.ToString());
        parser.HasFieldsEnclosedInQuotes = true;

        var rows = new List<string>();
        while (parser.ReadFields() is { } fields)
        {
            var row = string.Join(" | ", fields
                .Select(static field => field.ReplaceLineEndings(" ").Trim())
                .Where(static field => field.Length > 0));
            if (row.Length > 0)
            {
                rows.Add(row);
            }
        }

        return rows.Count == 0 ? [] : [new DocumentPart(string.Join('\n', rows), null)];
    }

    private static char DetectCsvSeparator(string text)
    {
        var comma = 0;
        var semicolon = 0;
        var tab = 0;
        var quoted = false;

        // Ignore delimiters inside quoted cells in the first record.
        // A doubled quote toggles the state twice and leaves it unchanged.
        foreach (var character in text.TrimStart('\r', '\n'))
        {
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted)
            {
                if (character is '\r' or '\n')
                {
                    break;
                }

                comma += character == ',' ? 1 : 0;
                semicolon += character == ';' ? 1 : 0;
                tab += character == '\t' ? 1 : 0;
            }
        }

        return semicolon > comma && semicolon >= tab ? ';' : tab > comma ? '\t' : ',';
    }
}
