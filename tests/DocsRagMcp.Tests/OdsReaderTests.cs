using System.IO.Compression;
using System.Xml;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class OdsReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Reads_sheets_numbers_and_skips_repeated_empty_cells_and_rows()
    {
        var path = WriteOds("workbook.ods", """
            <table:table table:name="Prices">
              <table:table-column table:number-columns-repeated="3"/>
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>Tier</text:p></table:table-cell>
                <table:table-cell table:number-columns-repeated="2"/>
                <table:table-cell office:value-type="string"><text:p>Price</text:p></table:table-cell>
                <table:table-cell table:number-columns-repeated="16382"/>
              </table:table-row>
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>Team</text:p></table:table-cell>
                <table:table-cell office:value-type="float" office:value="20.5"><text:p>20.5</text:p></table:table-cell>
                <table:table-cell table:number-columns-repeated="16382"/>
              </table:table-row>
              <table:table-row table:number-rows-repeated="1048574">
                <table:table-cell table:number-columns-repeated="16384"/>
              </table:table-row>
            </table:table>
            <table:table table:name="Empty">
              <table:table-row table:number-rows-repeated="1000">
                <table:table-cell table:number-columns-repeated="1000"/>
              </table:table-row>
            </table:table>
            <table:table table:name="Notes">
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>Region</text:p></table:table-cell>
                <table:table-cell office:value-type="string"><text:p>Contact</text:p></table:table-cell>
              </table:table-row>
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>EMEA</text:p></table:table-cell>
                <table:table-cell office:value-type="string"><text:p>Amira</text:p><text:p>Paris office</text:p></table:table-cell>
              </table:table-row>
            </table:table>
            """);

        Assert.Collection(DocumentReader.Read(path),
            prices =>
            {
                Assert.Equal("Sheet: Prices", prices.Location);
                Assert.Equal("Tier | Price\nTeam | 20.5", prices.Text);
                Assert.Equal("Tier | Price", prices.RepeatedHeader);
            },
            notes =>
            {
                Assert.Equal("Sheet: Notes", notes.Location);
                Assert.Equal("Region | Contact\nEMEA | Amira Paris office", notes.Text);
                Assert.Null(notes.RepeatedHeader);
            });
    }

    [Fact]
    public void Repeated_non_empty_cells_and_rows_are_kept_and_capped()
    {
        var path = WriteOds("repeat.ods", """
            <table:table table:name="Grid">
              <table:table-row>
                <table:table-cell table:number-columns-repeated="3"><text:p>X</text:p></table:table-cell>
              </table:table-row>
              <table:table-row table:number-rows-repeated="500">
                <table:table-cell><text:p>Row</text:p></table:table-cell>
              </table:table-row>
            </table:table>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        var lines = part.Text.Split('\n');
        Assert.Equal("X | X | X", lines[0]);
        Assert.Equal(101, lines.Length); // 1 header row + capped 100 repeated rows
    }

    [Fact]
    public void Annotations_inside_cells_are_excluded()
    {
        var path = WriteOds("notes.ods", """
            <table:table table:name="Sheet1">
              <table:table-row>
                <table:table-cell><office:annotation><text:p>Hidden comment</text:p></office:annotation><text:p>Visible</text:p></table:table-cell>
              </table:table-row>
            </table:table>
            """);

        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal("Visible", part.Text);
    }

    [Fact]
    public void Missing_content_is_rejected()
    {
        var path = _folder.Combine("missing.ods");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("other.xml");
        }

        Assert.Throws<InvalidDataException>(() => DocumentReader.Read(path));
    }

    [Fact]
    public void Document_type_definitions_are_not_processed()
    {
        var path = WriteOds("dtd.ods",
            "<table:table table:name=\"S\"><table:table-row><table:table-cell><text:p>&a;</text:p></table:table-cell></table:table-row></table:table>",
            "<!DOCTYPE office:document-content [<!ENTITY a 'unsafe'>]>");
        Assert.Throws<XmlException>(() => DocumentReader.Read(path));
    }

    [Theory]
    [InlineData("prices.ods")]
    [InlineData("PRICES.ODS")]
    public void Ods_extensions_are_supported(string name) =>
        Assert.True(DocumentReader.IsSupported(name));

    [Fact]
    public void Formatted_numbers_dates_and_percentages_make_the_first_row_a_header()
    {
        var path = WriteOds("prices.ods", """
            <table:table table:name="Prices">
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>Plan</text:p></table:table-cell>
                <table:table-cell office:value-type="string"><text:p>Price</text:p></table:table-cell>
                <table:table-cell office:value-type="string"><text:p>Valid from</text:p></table:table-cell>
              </table:table-row>
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>Team</text:p></table:table-cell>
                <table:table-cell office:value-type="currency" office:value="10.5"><text:p>10.50 €</text:p></table:table-cell>
                <table:table-cell office:value-type="date" office:date-value="2026-01-01"><text:p>01/01/26</text:p></table:table-cell>
              </table:table-row>
            </table:table>
            """);

        Assert.Equal("Plan | Price | Valid from", Assert.Single(DocumentReader.Read(path)).RepeatedHeader);
    }

    [Fact]
    public void Hidden_sheets_are_skipped()
    {
        var path = WriteOds("hidden.ods", """
            <table:table table:name="Prices" table:style-name="ta1">
              <table:table-row><table:table-cell office:value-type="string"><text:p>Team</text:p></table:table-cell></table:table-row>
            </table:table>
            <table:table table:name="Internal" table:style-name="ta2">
              <table:table-row><table:table-cell office:value-type="string"><text:p>Do not share</text:p></table:table-cell></table:table-row>
            </table:table>
            """, styles: """
            <office:automatic-styles>
              <style:style style:name="ta1" style:family="table"><style:table-properties table:display="true"/></style:style>
              <style:style style:name="ta2" style:family="table"><style:table-properties table:display="false"/></style:style>
            </office:automatic-styles>
            """);

        Assert.Equal("Sheet: Prices", Assert.Single(DocumentReader.Read(path)).Location);
    }

    private string WriteOds(string name, string body, string prefix = "", string styles = "")
    {
        var path = _folder.Combine(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("content.xml").Open());
        writer.Write($"""
            {prefix}<office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0">
              {styles}<office:body><office:spreadsheet>{body}</office:spreadsheet></office:body>
            </office:document-content>
            """);
        return path;
    }
}
