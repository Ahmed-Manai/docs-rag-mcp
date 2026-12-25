using System.IO.Compression;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class ExcelReaderTests
{
    [Fact]
    public void Reads_each_visible_sheet_with_shared_inline_and_plain_cells()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("book.XLSX");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(xml);
            }

            Add("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                    xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets>
                    <sheet name="Prices" sheetId="1" r:id="rId1"/>
                    <sheet name="Notes" sheetId="2" r:id="rId2"/>
                    <sheet name="Secrets" sheetId="3" state="hidden" r:id="rId3"/>
                    <sheet name="Drafts" sheetId="4" state="veryHidden" r:id="rId4"/>
                  </sheets>
                </workbook>
                """);
            Add("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Target="/xl/worksheets/sheet2.xml"/>
                  <Relationship Id="rId3" Target="worksheets/sheet3.xml"/>
                  <Relationship Id="rId4" Target="worksheets/sheet4.xml"/>
                </Relationships>
                """);
            Add("xl/sharedStrings.xml", """
                <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <si><t>Widget</t></si>
                  <si><r><t>Two</t></r><r><t> pack</t></r></si>
                  <si><t>Phonetic</t><rPh><t>ふりがな</t></rPh></si>
                </sst>
                """);
            Add("xl/worksheets/sheet1.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData>
                    <row r="1">
                      <c r="A1" t="s"><v>0</v></c>
                      <c r="B1" t="s"><v>1</v></c>
                      <c r="C1" t="inlineStr"><is><t>5 €</t></is></c>
                      <c r="D1"><v>42</v></c>
                      <c r="E1" t="b"><v>1</v></c>
                    </row>
                    <row r="2">
                      <c r="A2"><v></v></c>
                      <c r="B2" t="inlineStr"><is><r><t>Inline</t></r><r><t> runs</t></r></is></c>
                      <c r="C2" t="s"><v>2</v></c>
                    </row>
                    <row r="3"/>
                  </sheetData>
                </worksheet>
                """);
            Add("xl/worksheets/sheet2.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData><row r="1"><c r="A1" t="s"><v>0</v></c></row></sheetData>
                </worksheet>
                """);
            Add("xl/worksheets/sheet3.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>hidden</t></is></c></row></sheetData>
                </worksheet>
                """);
            Add("xl/worksheets/sheet4.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>very hidden</t></is></c></row></sheetData>
                </worksheet>
                """);
        }

        Assert.True(DocumentReader.IsSupported(path));
        var parts = DocumentReader.Read(path);
        Assert.Equal(2, parts.Count);
        Assert.Equal("Sheet: Prices", parts[0].Location);
        Assert.Equal("Widget | Two pack | 5 € | 42 | 1\nInline runs | Phonetic", parts[0].Text);
        Assert.Equal("Sheet: Notes", parts[1].Location);
        Assert.Equal("Widget", parts[1].Text);
    }

    [Fact]
    public void Skips_sheets_with_no_text_and_rejects_a_workbook_without_sheets()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("empty.xlsx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(xml);
            }

            Add("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                    xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Blank" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Add("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            Add("xl/worksheets/sheet1.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData><row r="1"><c r="A1"><v></v></c></row></sheetData>
                </worksheet>
                """);
        }

        Assert.Empty(DocumentReader.Read(path));

        using (var zip = ZipFile.Open(path + ".none", ZipArchiveMode.Create)) { }
        Assert.Throws<InvalidDataException>(() => DocumentReader.ReadExcel(File.OpenRead(path + ".none")));
    }

    [Fact]
    public void First_row_is_the_header_when_it_has_no_numbers_and_the_rows_below_do()
    {
        using var folder = new TempFolder();
        var prices = folder.Combine("prices.xlsx");
        Workbook.Write(prices, "Prices", [["Plan", "Region", "Price per seat"], ["Team", "Europe", "20"], ["Team", "Brazil", "18"]]);
        var glossary = folder.Combine("glossary.xlsx");
        Workbook.Write(glossary, "Glossary", [["SSO", "Single sign-on"], ["Seat", "One named user"]]);
        var years = folder.Combine("years.xlsx");
        Workbook.Write(years, "Years", [["2025", "Launch"], ["2026", "Growth"]]);

        Assert.Equal("Plan | Region | Price per seat", Assert.Single(DocumentReader.Read(prices)).RepeatedHeader);
        Assert.Null(Assert.Single(DocumentReader.Read(glossary)).RepeatedHeader);
        Assert.Null(Assert.Single(DocumentReader.Read(years)).RepeatedHeader);
    }
}
