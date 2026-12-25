using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

// Files written by real programs (see Fixtures/README.md), so the readers are checked against
// what LibreOffice and others actually write, not only against documents built by hand.
public sealed class RealFileTests
{
    private const string Intro = "Book economy class for flights under six hours. Don’t book “business class” – it isn’t refunded.";
    private const string Table = "City | Nightly limit\nParis | €180\nTunis | €120";
    private const string Approval = "Your manager approves any trip that costs more than €2,000.";

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Fact]
    public void A_csv_export_keeps_one_line_per_record()
    {
        var part = Assert.Single(DocumentReader.Read(Fixture("contacts.csv")));
        Assert.Equal(new DocumentPart(
            "City | Address | Notes\nParis | 12 rue de la Paix, 75002 | Badge at reception Ask for \"Hélène\"\nTunis | Les Berges du Lac",
            null), part);
    }

    // The same document, as Writer saves it in three formats, reads the same way in each.
    [Theory]
    [InlineData("travel-policy.html")]
    [InlineData("travel-policy.docx")]
    [InlineData("travel-policy.odt")]
    public void A_writer_document_is_split_at_its_headings(string name)
    {
        Assert.Equal([
            new DocumentPart("Travel policy\n\n" + Intro, "Travel policy"),
            new DocumentPart("Hotels\n\nThe nightly limit depends on the city.\n\n" + Table, "Hotels"),
            new DocumentPart("Receipts\n\n- Keep every receipt for ninety days.\n- Upload them to the expense tool within a week.", "Receipts"),
            new DocumentPart("Approvals\n\n" + Approval, "Approvals"),
        ], DocumentReader.Read(Fixture(name)));
    }

    // Writer's EPUB export writes headings as styled paragraphs, not h1-h3, so the chapter is one
    // part, named from the table of contents. Its table still reads one row per line.
    [Fact]
    public void A_writer_epub_is_one_chapter_named_from_its_table_of_contents()
    {
        var part = Assert.Single(DocumentReader.Read(Fixture("travel-policy.epub")));

        Assert.Equal("Travel policy", part.Location);
        Assert.Contains(Intro, part.Text);
        Assert.Contains(Table, part.Text);
        Assert.Contains(Approval, part.Text);
    }

    [Fact]
    public void A_writer_pdf_keeps_its_text_by_page()
    {
        var part = Assert.Single(DocumentReader.Read(Fixture("travel-policy.pdf")));

        Assert.Equal("Travel policy (page 1)", part.Location);
        Assert.Contains("Paris €180", part.Text);
        Assert.Contains("Keep every receipt for ninety days.", part.Text);
        Assert.Contains(Approval, part.Text);
    }

    [Fact]
    public void An_impress_deck_has_one_part_per_slide_with_its_table_and_notes()
    {
        Assert.Equal([
            new DocumentPart(
                "Launch plan\nPilot with three customers in March\nGeneral availability in June\nNotes:\nMention that the pilot customers asked for SSO",
                "Slide 1: Launch plan"),
            new DocumentPart("Prices\nTier | Price per seat\nTeam | $20\nEnterprise | Contact sales", "Slide 2: Prices"),
        ], DocumentReader.Read(Fixture("launch-plan.pptx")));
    }

    [Fact]
    public void A_calc_workbook_has_one_part_per_visible_sheet()
    {
        Assert.Equal([
            new DocumentPart("Tier | Seats | Price per seat\nTeam | 5 | 20\nEnterprise | Contact sales", "Sheet: Prices", "Tier | Seats | Price per seat"),
            new DocumentPart("SSO | Single sign-on\nSeat | One named user", "Sheet: Glossary"),
        ], DocumentReader.Read(Fixture("price-list.xlsx")));
    }
}
