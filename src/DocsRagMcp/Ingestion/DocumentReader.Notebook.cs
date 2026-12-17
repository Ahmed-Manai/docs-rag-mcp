using System.Text;
using System.Text.Json;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    private static IReadOnlyList<DocumentPart> ReadNotebook(Stream stream)
    {
        try
        {
            using var notebook = JsonDocument.Parse(stream);
            if (notebook.RootElement.ValueKind != JsonValueKind.Object
                || !notebook.RootElement.TryGetProperty("cells", out var cells)
                || cells.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Expected a notebook with a cells array.");
            }

            var markdown = new StringBuilder();
            foreach (var cell in cells.EnumerateArray())
            {
                var type = cell.GetProperty("cell_type").GetString();
                if (type is not ("markdown" or "code"))
                {
                    continue;
                }

                var source = cell.GetProperty("source");
                var text = source.ValueKind == JsonValueKind.Array
                    ? string.Concat(source.EnumerateArray().Select(line => line.GetString()))
                    : source.GetString();

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (type == "code")
                {
                    // A code cell may itself contain Markdown fences.
                    var fenceLength = 3;
                    foreach (var line in text.AsSpan().EnumerateLines())
                    {
                        var trimmed = line.TrimStart();
                        var ticks = trimmed.Length - trimmed.TrimStart('`').Length;
                        fenceLength = Math.Max(fenceLength, ticks + 1);
                    }

                    var fence = new string('`', fenceLength);
                    markdown.AppendLine(fence).AppendLine(text.TrimEnd('\r', '\n')).AppendLine(fence);
                }
                else
                {
                    markdown.AppendLine(text);
                }

                markdown.AppendLine();
            }

            return SplitMarkdown(markdown.ToString());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidDataException("Could not read the notebook cells.", ex);
        }
    }
}
