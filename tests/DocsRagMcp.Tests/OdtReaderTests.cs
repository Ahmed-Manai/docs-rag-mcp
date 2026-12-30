using System.IO.Compression;
using System.Xml;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class OdtReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Odt_document_is_split_at_the_first_three_heading_levels()
    {
        var path = WriteOdt("report.odt", """
            <text:p>Introduction.</text:p>
            <text:h text:outline-level="1">Travel</text:h>
            <text:p>Book early.</text:p>
            <text:h text:outline-level="2">Hotels</text:h>
            <text:p>Stay in Malmö.</text:p>
            <text:h text:outline-level="3">Prices</text:h>
            <text:h text:outline-level="4">Details</text:h>
            <text:p>220 EUR.</text:p>
            """);

        Assert.Collection(DocumentReader.Read(path),
            part => Assert.Equal((null, "Introduction."), (part.Location, part.Text)),
            part => Assert.Equal(("Travel", "Travel\n\nBook early."), (part.Location, part.Text)),
            part => Assert.Equal(("Hotels", "Hotels\n\nStay in Malmö."), (part.Location, part.Text)),
            part => Assert.Equal(("Prices", "Prices\n\nDetails\n\n220 EUR."), (part.Location, part.Text)));
    }

    [Fact]
    public void Inline_formatting_and_explicit_whitespace_are_preserved()
    {
        var path = WriteOdt("inline.odt", """
            <text:p>Use <text:span>the guide</text:span><text:s text:c="2"/>today.<text:line-break/>Next<text:tab/>line.</text:p>
            <text:p><office:annotation><text:p>Hidden note</text:p></office:annotation>Visible.</text:p>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal("Use the guide  today.\nNext\tline.\n\nVisible.", part.Text);
    }

    [Fact]
    public void Heading_only_sections_are_skipped()
    {
        var path = WriteOdt("headings.odt", """
            <text:h text:outline-level="1">Empty</text:h>
            <text:h text:outline-level="2">Content</text:h>
            <text:p>Details.</text:p>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal(("Content", "Content\n\nDetails."), (part.Location, part.Text));
    }

    [Fact]
    public void Tracked_changes_are_not_indexed_and_space_counts_are_bounded()
    {
        var path = WriteOdt("changes.odt", """
            <text:tracked-changes><text:changed-region><text:deletion><text:p>Deleted text.</text:p></text:deletion></text:changed-region></text:tracked-changes>
            <text:p>Visible<text:s text:c="2147483647"/>text.</text:p>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal("Visible  text.", part.Text);
    }

    [Fact]
    public void List_items_are_kept_together_without_duplicating_nested_items()
    {
        var path = WriteOdt("lists.odt", """
            <text:h text:outline-level="1">Travel</text:h>
            <text:list>
              <text:list-item><text:p>Book early.</text:p><text:p>Use the guide.</text:p>
                <text:list><text:list-item><text:p>Check dates.</text:p></text:list-item></text:list>
              </text:list-item>
              <text:list-item><text:p>Bring ID.</text:p></text:list-item>
            </text:list>
            <text:p>Done.</text:p>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal(("Travel", "Travel\n\n- Book early. Use the guide.\n- Check dates.\n- Bring ID.\n\nDone."), (part.Location, part.Text));
    }

    [Fact]
    public void Table_rows_keep_cells_and_multiple_paragraphs_together()
    {
        var path = WriteOdt("table.odt", """
            <text:h text:outline-level="1">Limits</text:h>
            <table:table>
              <table:table-header-rows>
                <table:table-row>
                  <table:table-cell><text:p>City</text:p></table:table-cell>
                  <table:table-cell><text:p>Note</text:p></table:table-cell>
                  <table:table-cell><text:p>Limit</text:p></table:table-cell>
                </table:table-row>
              </table:table-header-rows>
              <table:table-row>
                <table:table-cell><text:p>Paris<text:line-break/>Centre</text:p></table:table-cell>
                <table:table-cell><text:p/></table:table-cell>
                <table:table-cell><text:p>220 EUR</text:p><text:p>per night</text:p></table:table-cell>
              </table:table-row>
            </table:table>
            <text:h text:outline-level="2">Other</text:h>
            <text:p>Details.<text:line-break/>Next line.</text:p>
            """);

        Assert.Collection(DocumentReader.Read(path),
            part => Assert.Equal(("Limits", "Limits\n\nCity | Note | Limit\nParis Centre |  | 220 EUR per night"), (part.Location, part.Text)),
            part => Assert.Equal(("Other", "Other\n\nDetails.\nNext line."), (part.Location, part.Text)));
    }

    [Fact]
    public void Lists_and_tables_do_not_index_annotations_or_tracked_changes()
    {
        var path = WriteOdt("excluded.odt", """
            <text:tracked-changes><text:changed-region><text:deletion>
              <text:list><text:list-item><text:p>Deleted</text:p></text:list-item></text:list>
            </text:deletion></text:changed-region></text:tracked-changes>
            <text:list><text:list-item><text:p>Visible<office:annotation><text:p>Hidden</text:p></office:annotation></text:p></text:list-item></text:list>
            <table:table><table:table-row>
              <table:table-cell><text:p>Paris</text:p></table:table-cell>
              <table:table-cell><text:p>220<text:s text:c="2147483647"/>EUR</text:p></table:table-cell>
            </table:table-row></table:table>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal("- Visible\n\nParis | 220  EUR", part.Text);
    }

    [Fact]
    public void Missing_content_is_rejected()
    {
        var path = _folder.Combine("missing.odt");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("other.xml");
        }

        Assert.Throws<InvalidDataException>(() => DocumentReader.Read(path));
    }

    [Fact]
    public void Document_type_definitions_are_not_processed()
    {
        var path = WriteOdt("dtd.odt", "<text:p>&a;</text:p>",
            "<!DOCTYPE office:document-content [<!ENTITY a 'unsafe'>]>");
        Assert.Throws<XmlException>(() => DocumentReader.Read(path));
    }

    [Theory]
    [InlineData("report.odt")]
    [InlineData("REPORT.ODT")]
    public void Odt_extensions_are_supported(string name) =>
        Assert.True(DocumentReader.IsSupported(name));

    private string WriteOdt(string name, string body, string prefix = "")
    {
        var path = _folder.Combine(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("content.xml").Open());
        writer.Write($"""
            {prefix}<office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0">
              <office:body><office:text>{body}</office:text></office:body>
            </office:document-content>
            """);
        return path;
    }
}
