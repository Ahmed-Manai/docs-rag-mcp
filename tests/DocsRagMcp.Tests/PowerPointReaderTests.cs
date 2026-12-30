using System.IO.Compression;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class PowerPointReaderTests
{
    [Fact]
    public void Keeps_soft_line_breaks_outside_tables_and_flattens_table_cells()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("breaks.pptx");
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
                  <p:sldIdLst><p:sldId r:id="slide"/></p:sldIdLst>
                </p:presentation>
                """);
            Add("_rels/presentation.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="slide" Target="slides/slide1.xml"/>
                </Relationships>
                """);
            Add("slides/slide1.xml", """
                <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                    xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
                  <p:sp><p:ph type="title"/><p:txBody>
                    <a:p><a:r><a:t>Quarterly</a:t></a:r><a:br/><a:r><a:t>Results</a:t></a:r></a:p>
                  </p:txBody></p:sp>
                  <p:sp><p:txBody>
                    <a:p><a:r><a:t>Revenue grew</a:t></a:r><a:br/><a:r><a:t>in every region</a:t></a:r></a:p>
                    <a:p><a:r><a:t>Slide </a:t></a:r><a:fld><a:t>1</a:t></a:fld><a:r><a:t> overview</a:t></a:r></a:p>
                  </p:txBody></p:sp>
                  <p:graphicFrame><a:graphic><a:graphicData><a:tbl><a:tr>
                    <a:tc><a:txBody><a:p><a:r><a:t>North</a:t></a:r><a:br/><a:r><a:t>Region</a:t></a:r></a:p></a:txBody></a:tc>
                    <a:tc><a:txBody><a:p><a:r><a:t>Growth</a:t></a:r></a:p></a:txBody></a:tc>
                  </a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>
                </p:sld>
                """);
            Add("slides/_rels/slide1.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="notes" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/notesSlide"
                      Target="../notesSlides/notesSlide1.xml"/>
                </Relationships>
                """);
            Add("notesSlides/notesSlide1.xml", """
                <p:notes xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                    xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
                  <p:sp><p:ph type="body"/><p:txBody>
                    <a:p><a:r><a:t>Discuss</a:t></a:r><a:br/><a:r><a:t>next steps</a:t></a:r></a:p>
                  </p:txBody></p:sp>
                </p:notes>
                """);
        }

        var slide = Assert.Single(DocumentReader.Read(path));
        Assert.Equal("Slide 1: Quarterly Results", slide.Location);
        Assert.Equal("Quarterly\nResults\nRevenue grew\nin every region\nSlide 1 overview\nNorth Region | Growth\nNotes:\nDiscuss\nnext steps", slide.Text);
    }

    [Fact]
    public void Reads_slides_in_order_with_titles_table_rows_and_notes()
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
            Add("slides/_rels/slide2.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="n" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/notesSlide"
                      Target="../notesSlides/notesSlide9.xml"/>
                </Relationships>
                """);
            Add("notesSlides/notesSlide9.xml", """
                <p:notes xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                    xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
                  <p:sp><p:nvSpPr><p:nvPr><p:ph type="sldImg"/></p:nvPr></p:nvSpPr>
                    <p:txBody><a:p><a:r><a:t>Thumbnail</a:t></a:r></a:p></p:txBody></p:sp>
                  <p:sp><p:nvSpPr><p:nvPr><p:ph type="body"/></p:nvPr></p:nvSpPr><p:txBody>
                    <a:p><a:r><a:t>Phase </a:t></a:r><a:r><a:t>one</a:t></a:r></a:p>
                    <a:p/><a:p><a:r><a:t>Phase two</a:t></a:r></a:p>
                  </p:txBody></p:sp>
                  <p:sp><p:nvSpPr><p:nvPr><p:ph type="sldNum"/></p:nvPr></p:nvSpPr>
                    <p:txBody><a:p><a:fld><a:t>99</a:t></a:fld></a:p></p:txBody></p:sp>
                </p:notes>
                """);
        }

        Assert.True(DocumentReader.IsSupported(path));
        var slides = DocumentReader.Read(path);
        Assert.Equal(2, slides.Count);
        Assert.Equal("Slide 1: Launch plan", slides[0].Location);
        Assert.Equal("Launch plan\nTier |  | Price\nTeam annual | $20\nDetails\nNotes:\nPhase one\nPhase two", slides[0].Text);
        Assert.Equal("Slide 2", slides[1].Location);
        Assert.Equal("Backup plan\nDetails", slides[1].Text);
    }
}
