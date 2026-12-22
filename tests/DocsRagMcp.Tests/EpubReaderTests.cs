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

    [Fact]
    public void Names_chapters_from_the_table_of_contents()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("book.epub");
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
                    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                    <item id="one" href="text/one.xhtml" media-type="application/xhtml+xml"/>
                    <item id="two" href="text/two.xhtml" media-type="application/xhtml+xml"/>
                    <item id="three" href="text/three.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine><itemref idref="one"/><itemref idref="two"/><itemref idref="three"/></spine>
                </package>
                """);
            Write("Book/nav.xhtml", """
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                  <body><nav epub:type="toc">
                    <ol>
                      <li><a href="text/one.xhtml">Chapter 1: Start</a></li>
                      <li><a href="text/two.xhtml">Chapter 2: Ignored</a></li>
                      <li><a href="text/three.xhtml#deploy">Chapter 3: Deployment</a></li>
                    </ol>
                  </nav></body>
                </html>
                """);
            Write("Book/text/one.xhtml", "<html><head><title>My Book</title></head><body><p>Intro.</p></body></html>");
            Write("Book/text/two.xhtml", "<html><head><title>My Book</title></head><body><h1>Heading wins</h1><p>Body.</p></body></html>");
            Write("Book/text/three.xhtml", "<html><head><title>My Book</title></head><body><p>Deploy.</p></body></html>");

            void Write(string name, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        Assert.Equal([
            new DocumentPart("Intro.", "Chapter 1: Start"),
            new DocumentPart("Heading wins\n\nBody.", "Heading wins"),
            new DocumentPart("Deploy.", "Chapter 3: Deployment"),
        ], DocumentReader.Read(path));
    }
}
