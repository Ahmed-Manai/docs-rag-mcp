using System.IO.Compression;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class OdpReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Odp_slides_are_parts_with_a_title_list_table_and_notes()
    {
        var path = WriteOdp("deck.odp", """
            <draw:page draw:name="page1">
              <draw:frame presentation:class="title"><draw:text-box><text:p>Launch plan</text:p></draw:text-box></draw:frame>
              <draw:frame presentation:class="outline"><draw:text-box>
                <text:list>
                  <text:list-item><text:p>Phase one</text:p></text:list-item>
                  <text:list-item><text:p>Phase<text:s/>two</text:p></text:list-item>
                </text:list>
              </draw:text-box></draw:frame>
              <draw:frame><table:table>
                <table:table-row>
                  <table:table-cell><text:p>Tier</text:p></table:table-cell>
                  <table:table-cell><text:p>Price</text:p></table:table-cell>
                </table:table-row>
                <table:table-row>
                  <table:table-cell><text:p>Team<text:line-break/>plan</text:p></table:table-cell>
                  <table:table-cell><text:p>$20</text:p><text:p>annual</text:p></table:table-cell>
                </table:table-row>
              </table:table></draw:frame>
              <presentation:notes>
                <draw:frame presentation:class="notes"><draw:text-box>
                  <text:p>Say this out loud</text:p><text:p>Then pause.</text:p>
                </draw:text-box></draw:frame>
              </presentation:notes>
            </draw:page>
            <draw:page draw:name="page2">
              <draw:frame><draw:text-box><text:p>Just details.<text:line-break/>Next line.</text:p></draw:text-box></draw:frame>
            </draw:page>
            <draw:page draw:name="page3">
              <draw:frame><draw:text-box><text:p/></draw:text-box></draw:frame>
            </draw:page>
            """);

        Assert.Collection(DocumentReader.Read(path),
            part => Assert.Equal(
                ("Slide 1: Launch plan", "Launch plan\nPhase one\nPhase two\nTier | Price\nTeam plan | $20 annual\nNotes:\nSay this out loud\nThen pause."),
                (part.Location, part.Text)),
            part => Assert.Equal(("Slide 2", "Just details.\nNext line."), (part.Location, part.Text)));
    }

    [Fact]
    public void Text_in_drawn_and_grouped_shapes_is_read()
    {
        var path = WriteOdp("shapes.odp", """
            <draw:page draw:name="page1">
              <draw:frame presentation:class="title"><draw:text-box><text:p>Print settings</text:p></draw:text-box></draw:frame>
              <draw:custom-shape><text:p>Layer height 0.2 mm</text:p></draw:custom-shape>
              <draw:g>
                <draw:frame><draw:text-box><text:p>Material</text:p></draw:text-box></draw:frame>
                <draw:g><draw:custom-shape><text:p>ABS</text:p></draw:custom-shape></draw:g>
              </draw:g>
              <presentation:notes>
                <draw:frame presentation:class="notes"><draw:text-box><text:p>Mention the enclosure.</text:p></draw:text-box></draw:frame>
              </presentation:notes>
            </draw:page>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal(("Slide 1: Print settings", "Print settings\nLayer height 0.2 mm\nMaterial\nABS\nNotes:\nMention the enclosure."),
            (part.Location, part.Text));
    }

    [Fact]
    public void Missing_content_is_rejected()
    {
        var path = _folder.Combine("missing.odp");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("other.xml");
        }

        Assert.Throws<InvalidDataException>(() => DocumentReader.Read(path));
    }

    [Theory]
    [InlineData("deck.odp")]
    [InlineData("DECK.ODP")]
    public void Odp_extensions_are_supported(string name) => Assert.True(DocumentReader.IsSupported(name));

    private string WriteOdp(string name, string body)
    {
        var path = _folder.Combine(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("content.xml").Open());
        writer.Write($"""
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0">
              <office:body><office:presentation>{body}</office:presentation></office:body>
            </office:document-content>
            """);
        return path;
    }
}
