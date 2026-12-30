using System.IO.Compression;
using System.Xml.Linq;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    private static readonly XNamespace OdfDraw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace OdfPresentation = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";

    /// <summary>
    /// Reads OpenDocument Presentation (.odp) as one part per slide, shaped like the
    /// PowerPoint reader: located as "Slide 3: Title" (or "Slide 3"), frames in order,
    /// then "Notes:" and the speaker notes. Text in drawn shapes and grouped shapes is read
    /// too. Tables are one row per line.
    /// </summary>
    public static IReadOnlyList<DocumentPart> ReadOdp(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var document = LoadPart(zip, "content.xml")
            ?? throw new InvalidDataException("The file has no content.xml part, so it is not an OpenDocument Presentation.");
        var presentation = document.Root?.Element(OdfOffice + "body")?.Element(OdfOffice + "presentation")
            ?? throw new InvalidDataException("The file has no OpenDocument Presentation body.");

        var parts = new List<DocumentPart>();
        var number = 0;
        foreach (var page in presentation.Elements(OdfDraw + "page"))
        {
            number++;
            var lines = new List<string>();
            string? title = null;
            // Text boxes and tables are frames; rectangles, arrows and callouts with text are custom
            // shapes. Either can sit inside a group (draw:g), at any depth.
            foreach (var shape in page.Descendants().Where(element =>
                         IsOdpTextShape(element)
                         && !element.Ancestors().Any(ancestor =>
                             IsOdpTextShape(ancestor) || ancestor.Name == OdfPresentation + "notes")))
            {
                var isTitle = (string?)shape.Attribute(OdfPresentation + "class") is "title" or "subtitle";
                foreach (var line in FrameLines(shape))
                {
                    if (isTitle) title ??= line;
                    lines.Add(line);
                }
            }

            var notes = page.Element(OdfPresentation + "notes") is { } notesElement
                ? notesElement.Descendants(OdfDraw + "frame")
                    .Where(frame => (string?)frame.Attribute(OdfPresentation + "class") == "notes")
                    .SelectMany(FrameLines).ToList()
                : [];
            if (notes.Count > 0)
            {
                lines.Add("Notes:");
                lines.AddRange(notes);
            }

            if (lines.Count > 0)
            {
                parts.Add(new DocumentPart(string.Join("\n", lines),
                    title is null ? $"Slide {number}" : $"Slide {number}: {title}"));
            }
        }

        return parts;

        static bool IsOdpTextShape(XElement element) =>
            element.Name == OdfDraw + "frame" || element.Name == OdfDraw + "custom-shape";

        IEnumerable<string> FrameLines(XElement frame)
        {
            foreach (var element in frame.Descendants().Where(element =>
                         element.Name == OdfText + "p" || element.Name == OdfText + "h"
                         || element.Name == OdfTable + "table"))
            {
                // Table cells own their paragraphs; only the table itself is a block.
                if (element.Ancestors().Any(ancestor => ancestor.Name == OdfTable + "table" || IsOdtParagraph(ancestor)))
                {
                    continue;
                }

                if (element.Name == OdfTable + "table")
                {
                    foreach (var row in element.Descendants(OdfTable + "table-row").Where(row =>
                                 row.Ancestors(OdfTable + "table").FirstOrDefault() == element))
                    {
                        var cells = row.Elements()
                            .Where(cell => cell.Name == OdfTable + "table-cell" || cell.Name == OdfTable + "covered-table-cell")
                            .Select(cell => string.Join(" ", cell.Descendants().Where(IsOdtParagraph)
                                .Select(paragraph => OdtParagraphText(paragraph).Trim())
                                .Where(text => text.Length > 0)).ReplaceLineEndings(" "))
                            .ToList();
                        if (cells.Any(cell => cell.Length > 0)) yield return string.Join(" | ", cells);
                    }

                    continue;
                }

                var text = OdtParagraphText(element).Trim();
                if (text.Length > 0) yield return text;
            }
        }
    }
}
