using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    private static readonly XNamespace OdfOffice = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace OdfText = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    private static readonly XNamespace OdfTable = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    /// <summary>Reads OpenDocument Text (.odt), splitting at outline levels 1 to 3 and keeping lists and tables readable.</summary>
    public static IReadOnlyList<DocumentPart> ReadOdt(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var document = LoadPart(zip, "content.xml")
            ?? throw new InvalidDataException("The file has no content.xml part, so it is not an OpenDocument Text document.");
        var body = document.Root?.Element(OdfOffice + "body")?.Element(OdfOffice + "text")
            ?? throw new InvalidDataException("The file has no OpenDocument Text body.");

        var parts = new List<DocumentPart>();
        var current = new StringBuilder();
        string? heading = null;
        var hasContent = false;

        XElement? listItem = null;

        foreach (var element in body.Descendants().Where(element =>
                     IsOdtParagraph(element) || element.Name == OdfTable + "table"))
        {
            // A table owns its cell paragraphs; annotations and nested paragraphs are not separate blocks.
            if (element.Ancestors().Any(ancestor =>
                    IsOdtParagraph(ancestor) || IsOdtExcluded(ancestor) || ancestor.Name == OdfTable + "table"))
            {
                continue;
            }

            if (element.Name == OdfTable + "table")
            {
                EndList();
                ReadTable(element);
                continue;
            }

            var text = OdtParagraphText(element).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (element.Name == OdfText + "h"
                && int.TryParse(element.Attribute(OdfText + "outline-level")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
                && level is >= 1 and <= 3)
            {
                Flush();
                heading = text;
                current.Append(text).Append("\n\n");
                continue;
            }

            hasContent = true;
            var item = element.Ancestors(OdfText + "list-item").FirstOrDefault();
            if (item is not null)
            {
                if (item == listItem)
                {
                    current.Append(' ').Append(text);
                }
                else
                {
                    if (listItem is not null)
                    {
                        current.Append('\n');
                    }

                    current.Append("- ").Append(text);
                    listItem = item;
                }

                continue;
            }

            EndList();
            current.Append(text).Append("\n\n");
        }

        Flush();
        return parts;

        void EndList()
        {
            if (listItem is not null)
            {
                current.Append("\n\n");
                listItem = null;
            }
        }

        void ReadTable(XElement table)
        {
            foreach (var row in table.Descendants(OdfTable + "table-row").Where(row =>
                         row.Ancestors(OdfTable + "table").FirstOrDefault() == table
                         && !row.Ancestors().Any(IsOdtExcluded)))
            {
                var cells = row.Elements().Where(cell =>
                        cell.Name == OdfTable + "table-cell" || cell.Name == OdfTable + "covered-table-cell")
                    .Select(cell => string.Join(" ", cell.Descendants().Where(IsOdtParagraph)
                        .Where(paragraph => !paragraph.Ancestors().Any(ancestor => IsOdtExcluded(ancestor) || IsOdtParagraph(ancestor)))
                        .Select(paragraph => OdtParagraphText(paragraph).Trim()).Where(text => text.Length > 0))
                        .ReplaceLineEndings(" "))
                    .ToList();

                if (cells.Any(cell => cell.Length > 0))
                {
                    current.Append(string.Join(" | ", cells)).Append('\n');
                    hasContent = true;
                }
            }

            current.Append('\n');
        }

        void Flush()
        {
            EndList();
            var text = CleanUp(current.ToString());
            current.Clear();

            if (hasContent && text.Length > 0)
            {
                parts.Add(new DocumentPart(text, heading));
            }

            hasContent = false;
        }
    }

    private static bool IsOdtParagraph(XElement element) =>
        element.Name == OdfText + "p" || element.Name == OdfText + "h";

    private static bool IsOdtExcluded(XElement element) =>
        element.Name == OdfOffice + "annotation" || element.Name == OdfText + "note"
        || element.Name == OdfText + "tracked-changes";

    private static string OdtParagraphText(XElement paragraph)
    {
        var text = new StringBuilder();
        foreach (var node in paragraph.DescendantNodes())
        {
            if (node.Ancestors().Any(IsOdtExcluded))
            {
                continue;
            }

            if (node is XText value)
            {
                text.Append(value.Value);
            }
            else if (node is XElement element)
            {
                if (element.Name == OdfText + "s")
                {
                    // A run of explicit spaces; cap expansion of untrusted attributes.
                    var count = int.TryParse(element.Attribute(OdfText + "c")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var spaces)
                        ? Math.Clamp(spaces, 1, 2) : 1;
                    // Whitespace is not significant for search; avoid amplifying compressed XML.
                    text.Append(' ', count);
                }
                else if (element.Name == OdfText + "tab")
                {
                    text.Append('\t');
                }
                else if (element.Name == OdfText + "line-break")
                {
                    text.Append('\n');
                }
            }
        }

        return text.ToString();
    }
}
