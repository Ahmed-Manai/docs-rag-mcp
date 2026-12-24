using System.IO.Compression;
using System.Xml.Linq;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    /// <summary>
    /// Reads an Excel workbook as one part per visible sheet, cited as "Sheet: name".
    /// Each row is one line, with its non-empty cells joined by " | ". Hidden and
    /// very hidden sheets are left out. Numbers and dates keep the value Excel stored.
    /// When the first row looks like column names (no numbers in it, numbers in the rows
    /// below), it is repeated in every chunk of the sheet.
    /// </summary>
    public static IReadOnlyList<DocumentPart> ReadExcel(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";

        var workbook = LoadPart(zip, "xl/workbook.xml")
            ?? throw new InvalidDataException("Missing Excel workbook.");
        var relationships = LoadPart(zip, "xl/_rels/workbook.xml.rels")
            ?? throw new InvalidDataException("Missing Excel relationships.");
        var targets = relationships.Descendants(rel + "Relationship")
            .Where(x => x.Attribute("Id") != null && (string?)x.Attribute("TargetMode") != "External")
            .ToDictionary(x => (string)x.Attribute("Id")!, x => (string?)x.Attribute("Target"));

        // A cell with t="s" holds an index into this table.
        var sharedStrings = LoadPart(zip, "xl/sharedStrings.xml")?.Root?
            .Elements(s + "si").Select(SharedText).ToList() ?? [];

        var parts = new List<DocumentPart>();
        foreach (var sheet in workbook.Descendants(s + "sheet"))
        {
            if ((string?)sheet.Attribute("state") is "hidden" or "veryHidden") continue;
            var name = (string?)sheet.Attribute("name") ?? "Sheet";
            if (!targets.TryGetValue((string?)sheet.Attribute(r + "id") ?? "", out var target)
                || string.IsNullOrWhiteSpace(target))
                throw new InvalidDataException($"Missing relationship for sheet {name}.");

            var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
            var data = LoadPart(zip, path)
                ?? throw new InvalidDataException($"Missing sheet {name}.");

            var lines = new List<string>();
            var numbers = new List<bool>();
            foreach (var row in data.Descendants(s + "row"))
            {
                var cells = row.Elements(s + "c")
                    .Select(cell => CellText(cell).Trim())
                    .Where(text => text.Length > 0)
                    .ToList();
                if (cells.Count == 0) continue;
                lines.Add(string.Join(" | ", cells));
                numbers.Add(cells.Any(IsNumber));
            }

            if (lines.Count > 0)
                parts.Add(new DocumentPart(string.Join("\n", lines), $"Sheet: {name}", LooksLikeHeader(numbers) ? lines[0] : null));
        }

        return parts;

        // One <si> is either one <t> or several runs <r><t>..</t></r> to join.
        // Phonetic hints (<rPh>) are not part of the cell's text.
        static string SharedText(XElement si) => string.Concat(si.Elements()
            .SelectMany(element => element.Name.LocalName switch
            {
                "t" => [element],
                "r" => element.Elements().Where(run => run.Name.LocalName == "t"),
                _ => [],
            })
            .Select(text => text.Value));

        string CellText(XElement cell)
        {
            var type = (string?)cell.Attribute("t");
            if (type == "inlineStr")
                return string.Concat(cell.Element(s + "is")?.Descendants(s + "t").Select(t => t.Value) ?? []);

            var value = (string?)cell.Element(s + "v");
            if (value is null) return "";
            return type == "s" && int.TryParse(value, out var index) && index >= 0 && index < sharedStrings.Count
                ? sharedStrings[index]
                : value;
        }
    }

    // Column names have no numbers, and the rows below them usually do. A table of text
    // only, such as a glossary, may have no header row at all, so its first row isn't
    // repeated: it would be an entry, not column names.
    private static bool LooksLikeHeader(List<bool> rowHasNumber) =>
        rowHasNumber.Count > 1 && !rowHasNumber[0] && rowHasNumber.Skip(1).Any(hasNumber => hasNumber);

    // A decimal comma counts too: CSV files separated by semicolons write prices as 20,5.
    private static bool IsNumber(string text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
        || double.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
}
