using System.IO.Compression;
using System.Xml.Linq;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    public static IReadOnlyList<DocumentPart> ReadPowerPoint(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";

        var presentation = LoadPart(zip, "ppt/presentation.xml")
            ?? throw new InvalidDataException("Missing PowerPoint presentation.");
        var relationships = LoadPart(zip, "ppt/_rels/presentation.xml.rels")
            ?? throw new InvalidDataException("Missing PowerPoint relationships.");
        var targets = relationships.Descendants(rel + "Relationship")
            .Where(x => x.Attribute("Id") != null && (string?)x.Attribute("TargetMode") != "External")
            .ToDictionary(x => (string)x.Attribute("Id")!, x => (string?)x.Attribute("Target"));

        var parts = new List<DocumentPart>();
        int number = 0;
        foreach (var id in presentation.Descendants(p + "sldId"))
        {
            number++;
            if (!targets.TryGetValue((string?)id.Attribute(r + "id") ?? "", out var target)
                || string.IsNullOrWhiteSpace(target))
                throw new InvalidDataException($"Missing relationship for slide {number}.");

            var path = target.StartsWith('/') ? target[1..] : "ppt/" + target;
            var slide = LoadPart(zip, path)
                ?? throw new InvalidDataException($"Missing slide {number}.");
            var paragraphs = new List<string>();
            string? title = null;
            foreach (var shape in slide.Descendants().Where(e => e.Name == p + "sp" || e.Name == p + "graphicFrame"))
            {
                if (shape.Name == p + "graphicFrame")
                {
                    var table = shape.Element(a + "graphic")?.Element(a + "graphicData")?.Element(a + "tbl");
                    if (table != null) paragraphs.AddRange(TableRows(table));
                    continue;
                }

                var isTitle = shape.Descendants(p + "ph")
                    .Any(ph => (string?)ph.Attribute("type") is "title" or "ctrTitle");
                foreach (var paragraph in shape.Descendants(a + "p"))
                {
                    var text = ParagraphText(paragraph);
                    if (text.Length == 0) continue;
                    if (isTitle) title ??= text.Replace('\n', ' ');
                    paragraphs.Add(text);
                }
            }

            var notes = ReadNotes(path).ToList();
            if (notes.Count > 0)
            {
                paragraphs.Add("Notes:");
                paragraphs.AddRange(notes);
            }

            if (paragraphs.Count > 0)
                parts.Add(new DocumentPart(string.Join("\n", paragraphs),
                    title == null ? $"Slide {number}" : $"Slide {number}: {title}"));
        }

        return parts;

        string ParagraphText(XElement paragraph) =>
            string.Concat(paragraph.Elements().Select(child =>
                child.Name == a + "br" ? "\n" :
                child.Name == a + "r" || child.Name == a + "fld" ? child.Element(a + "t")?.Value : null)).Trim();

        IEnumerable<string> TableRows(XElement table)
        {
            foreach (var row in table.Elements(a + "tr"))
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements(a + "tc"))
                {
                    var text = string.Join(" ", cell.Elements(a + "txBody").Elements(a + "p")
                        .Select(ParagraphText).Where(t => t.Length > 0)).ReplaceLineEndings(" ");
                    if (text.Length == 0 && (IsMerged(cell, "hMerge") || IsMerged(cell, "vMerge"))) continue;
                    cells.Add(text);
                }
                if (cells.Any(t => t.Length > 0)) yield return string.Join(" | ", cells);
            }
        }

        static bool IsMerged(XElement cell, string attribute) =>
            (string?)cell.Attribute(attribute) is "1" or "true";

        IEnumerable<string> ReadNotes(string slidePath)
        {
            var directory = slidePath[..(slidePath.LastIndexOf('/') + 1)];
            var slideName = slidePath[directory.Length..];
            var links = LoadPart(zip, $"{directory}_rels/{slideName}.rels");
            var link = links?.Root?.Elements(rel + "Relationship").FirstOrDefault(element =>
                (string?)element.Attribute("TargetMode") != "External"
                && ((string?)element.Attribute("Type"))?.EndsWith("/notesSlide", StringComparison.Ordinal) == true);
            var target = (string?)link?.Attribute("Target");
            var slideUri = new Uri("https://pptx.invalid/" + slidePath);
            if (string.IsNullOrWhiteSpace(target) || !Uri.TryCreate(slideUri, target, out var notesUri)
                || notesUri.Scheme != slideUri.Scheme || notesUri.Authority != slideUri.Authority)
                return [];

            var notes = LoadPart(zip, notesUri.AbsolutePath[1..]);
            return notes?.Descendants(p + "sp")
                .Where(shape => shape.Descendants(p + "ph").Any(ph => (string?)ph.Attribute("type") == "body"))
                .SelectMany(shape => shape.Descendants(a + "p"))
                .Select(ParagraphText)
                .Where(text => text.Length > 0) ?? [];
        }
    }
}
