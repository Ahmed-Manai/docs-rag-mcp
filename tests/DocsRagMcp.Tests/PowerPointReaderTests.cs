using System.IO.Compression;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class PowerPointReaderTests
{
    [Fact]
    public void Reads_slides_in_order_with_titles_and_inline_table_rows()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("deck.PPTX");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry("ppt/" + name).Open());
                writer.Write(xml);
            }

            Add("presentation.xml", """
                <p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                    xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <p:sldIdLst><p:sldId r:id="b"/><p:sldId r:id="a"/></p:sldIdLst>
                </p:presentation>
                """);
            Add("_rels/presentation.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="a" Target="slides/slide1.xml"/>
                  <Relationship Id="b" Target="/ppt/slides/slide2.xml"/>
                </Relationships>
                """);
            string Slide(string placeholder, string text, string table = "") => $"""
                <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                    xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
                  <p:sp>{placeholder}<p:txBody>
                    <a:p><a:r><a:t>{text}</a:t></a:r><a:r><a:t> plan</a:t></a:r></a:p>
                  </p:txBody></p:sp>
                  {table}
                  <p:sp><p:txBody><a:p><a:r><a:t>Details</a:t></a:r></a:p></p:txBody></p:sp>
                </p:sld>
                """;
            const string Table = """
                <p:graphicFrame><a:graphic><a:graphicData><a:tbl>
                  <a:tr>
                    <a:tc><a:txBody><a:p><a:r><a:t>Tier</a:t></a:r></a:p></a:txBody></a:tc>
                    <a:tc><a:txBody><a:p/></a:txBody></a:tc>
                    <a:tc><a:txBody><a:p><a:r><a:t>Price</a:t></a:r></a:p></a:txBody></a:tc>
                  </a:tr>
                  <a:tr>
                    <a:tc gridSpan="2"><a:txBody>
                      <a:p><a:r><a:t>Team</a:t></a:r></a:p>
                      <a:p><a:r><a:t>annual</a:t></a:r></a:p>
                    </a:txBody></a:tc>
                    <a:tc hMerge="1"><a:txBody><a:p/></a:txBody></a:tc>
                    <a:tc><a:txBody><a:p><a:r><a:t>$20</a:t></a:r></a:p></a:txBody></a:tc>
                  </a:tr>
                </a:tbl></a:graphicData></a:graphic></p:graphicFrame>
                """;
            Add("slides/slide1.xml", Slide("", "Backup"));
            Add("slides/slide2.xml", Slide("<p:ph type=\"ctrTitle\"/>", "Launch", Table));
        }

        Assert.True(DocumentReader.IsSupported(path));
        var slides = DocumentReader.Read(path);
        Assert.Equal(2, slides.Count);
        Assert.Equal("Slide 1: Launch plan", slides[0].Location);
        Assert.Equal("Launch plan\nTier |  | Price\nTeam annual | $20\nDetails", slides[0].Text);
        Assert.Equal("Slide 2", slides[1].Location);
        Assert.Contains("Backup plan", slides[1].Text);
    }
}
