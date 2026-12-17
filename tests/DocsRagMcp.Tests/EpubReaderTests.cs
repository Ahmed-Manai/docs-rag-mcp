using System.IO.Compression;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class EpubReaderTests
{
    [Fact]
    public void Reads_xhtml_sections_in_spine_order_and_skips_other_media()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("guide.EPUB");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write("META-INF/container.xml", """
                <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="Book/package.opf"/></rootfiles>
                </container>
                """);
            Write("Book/package.opf", """
                <package xmlns="http://www.idpf.org/2007/opf">
                  <manifest>
                    <item id="a" href="text/a.xhtml" media-type="application/xhtml+xml"/>
                    <item id="image" href="cover.svg" media-type="image/svg+xml"/>
                    <item id="z" href="../Chapters/z%20intro.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine><itemref idref="z"/><itemref idref="image"/><itemref idref="a"/></spine>
                </package>
                """);
            Write("Book/text/a.xhtml", "<html><body><h1>Finish</h1><p>Last.</p></body></html>");
            Write("Book/cover.svg", "<svg><text>Cover</text></svg>");
            Write("Chapters/z intro.xhtml", "<html><body><h1>Start</h1><p>First.</p><h2>Next</h2><p>Besök Malmö.</p></body></html>");

            void Write(string name, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        Assert.True(DocumentReader.IsSupported(path));
        Assert.Equal([
            new DocumentPart("Start\n\nFirst.", "Start"),
            new DocumentPart("Next\n\nBesök Malmö.", "Next"),
            new DocumentPart("Finish\n\nLast.", "Finish"),
        ], DocumentReader.Read(path));
    }
}
