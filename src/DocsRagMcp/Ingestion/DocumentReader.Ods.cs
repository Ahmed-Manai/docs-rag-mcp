using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    private const int MaxOdsRepeat = 100;

    private static readonly XNamespace OdfStyle = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";

    /// <summary>
    /// Reads an OpenDocument Spreadsheet (.ods) as one part per sheet that has text, cited as
    /// "Sheet: name". Each row is one line, with its non-empty cells joined by " | ".
    /// Empty repeated cells and rows (which Calc writes out to the sheet edge) are skipped
    /// without expanding them; repeated non-empty cells and rows are capped. When the first
    /// row looks like column names, it is repeated in every chunk of the sheet.
    /// </summary>
    public static IReadOnlyList<DocumentPart> ReadOds(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var document = LoadPart(zip, "content.xml")
            ?? throw new InvalidDataException("The file has no content.xml part, so it is not an OpenDocument Spreadsheet.");
        var spreadsheet = document.Root?.Element(OdfOffice + "body")?.Element(OdfOffice + "spreadsheet")
            ?? throw new InvalidDataException("The file has no OpenDocument Spreadsheet body.");

        // A hidden sheet has a table style with table:display="false", as in the Excel reader it is skipped.
        var hiddenStyles = document.Root?.Element(OdfOffice + "automatic-styles")?.Elements(OdfStyle + "style")
            .Where(style => (string?)style.Element(OdfStyle + "table-properties")?.Attribute(OdfTable + "display") == "false")
            .Select(style => (string?)style.Attribute(OdfStyle + "name"))
            .OfType<string>()
            .ToHashSet() ?? [];

        var parts = new List<DocumentPart>();

        foreach (var table in spreadsheet.Elements(OdfTable + "table"))
        {
            if (hiddenStyles.Contains((string?)table.Attribute(OdfTable + "style-name") ?? ""))
            {
                continue;
            }

            var name = (string?)table.Attribute(OdfTable + "name") ?? "Sheet";
            var lines = new List<string>();
            var numbers = new List<bool>();

            foreach (var row in table.Descendants(OdfTable + "table-row").Where(row =>
                         row.Ancestors(OdfTable + "table").FirstOrDefault() == table
                         && !row.Ancestors().Any(IsOdtExcluded)))
            {
                var cells = new List<string>();
                var hasNumber = false;
                foreach (var cell in row.Elements(OdfTable + "table-cell"))
                {
                    var text = OdsCellText(cell);
                    if (text.Length == 0)
                    {
                        // Calc pads rows with huge number-columns-repeated empty cells; never expand them.
                        continue;
                    }

                    // Calc shows numbers formatted (10.50 €, 15%, 2026-01-01), so the cell's value type
                    // says whether it holds a number, as Excel's raw values do.
                    hasNumber |= (string?)cell.Attribute(OdfOffice + "value-type") is "float" or "currency" or "percentage" or "date" or "time"
                        || IsNumber(text);

                    var colRepeat = ParseRepeat(cell.Attribute(OdfTable + "number-columns-repeated"));
                    for (var i = 0; i < colRepeat; i++)
                    {
                        cells.Add(text);
                    }
                }

                if (cells.Count == 0)
                {
                    // Skip empty rows without expanding number-rows-repeated.
                    continue;
                }

                var line = string.Join(" | ", cells);
                var rowRepeat = ParseRepeat(row.Attribute(OdfTable + "number-rows-repeated"));
                for (var i = 0; i < rowRepeat; i++)
                {
                    lines.Add(line);
                    numbers.Add(hasNumber);
                }
            }

            if (lines.Count > 0)
            {
                parts.Add(new DocumentPart(
                    string.Join("\n", lines),
                    $"Sheet: {name}",
                    LooksLikeHeader(numbers) ? lines[0] : null));
            }
        }

        return parts;

        static string OdsCellText(XElement cell) =>
            string.Join(" ", cell.Descendants(OdfText + "p")
                .Where(p => !p.Ancestors().Any(ancestor => IsOdtExcluded(ancestor) || IsOdtParagraph(ancestor)))
                .Select(p => OdtParagraphText(p).ReplaceLineEndings(" ").Trim())
                .Where(text => text.Length > 0));

        static int ParseRepeat(XAttribute? attribute) =>
            attribute is not null
            && int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, 1, MaxOdsRepeat)
                : 1;
    }
}
