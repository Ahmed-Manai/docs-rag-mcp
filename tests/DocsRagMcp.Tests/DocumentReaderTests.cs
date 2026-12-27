using DocsRagMcp.Ingestion;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Writer;

namespace DocsRagMcp.Tests;

public class DocumentReaderTests
{
    [Fact]
    public void Markdown_is_split_at_headings()
    {
        var parts = DocumentReader.SplitMarkdown("Intro text.\n\n# Install\nRun the installer.\n\n## Windows\nUse winget.\n");

        Assert.Collection(
            parts,
            part =>
            {
                Assert.Null(part.Location);
                Assert.Equal("Intro text.", part.Text);
            },
            part =>
            {
                Assert.Equal("Install", part.Location);
                Assert.Contains("Run the installer.", part.Text);
            },
            part =>
            {
                Assert.Equal("Windows", part.Location);
                Assert.Contains("Use winget.", part.Text);
            });
    }

    [Fact]
    public void Hash_lines_inside_code_blocks_are_not_headings()
    {
        var part = Assert.Single(DocumentReader.SplitMarkdown("# Setup\n```bash\n# install dependencies\nnpm install\n```\nDone."));

        Assert.Equal("Setup", part.Location);
        Assert.Contains("# install dependencies", part.Text);
    }

    [Fact]
    public void Heading_with_no_text_of_its_own_is_skipped()
    {
        var part = Assert.Single(DocumentReader.SplitMarkdown("# Guide\n## Part one\nSome text."));

        Assert.Equal("Part one", part.Location);
    }

    [Theory]
    [InlineData("title: Travel policy")]
    [InlineData("title: \"Travel policy\"")]
    [InlineData("title: 'Travel policy'")]
    public void Front_matter_is_left_out_and_its_title_names_the_text_before_the_first_heading(string titleLine)
    {
        var parts = DocumentReader.SplitMarkdown(
            $"---\n{titleLine}\ntags: [hr, travel]\n---\n\nBook trips early.\n\n# Hotels\nUse the travel portal.\n");

        Assert.Collection(
            parts,
            part =>
            {
                Assert.Equal("Travel policy", part.Location);
                Assert.Equal("Book trips early.", part.Text);
            },
            part =>
            {
                Assert.Equal("Hotels", part.Location);
                Assert.Equal("# Hotels\nUse the travel portal.", part.Text);
            });
    }

    [Fact]
    public void Front_matter_without_a_title_is_left_out()
    {
        var part = Assert.Single(DocumentReader.SplitMarkdown("---\r\nlayout: post\r\ndate: 2026-01-05\r\n...\r\n# Release notes\r\nFaster search."));

        Assert.Equal("Release notes", part.Location);
        Assert.Equal("# Release notes\nFaster search.", part.Text);
    }

    [Fact]
    public void Horizontal_rule_later_in_the_file_is_kept()
    {
        var part = Assert.Single(DocumentReader.SplitMarkdown("Intro.\n\n---\n\ntitle: not front matter\n\n---\n\nMore text."));

        Assert.Null(part.Location);
        Assert.Equal("Intro.\n\n---\n\ntitle: not front matter\n\n---\n\nMore text.", part.Text);
    }

    [Fact]
    public void Opening_rule_without_a_closing_one_is_kept()
    {
        var part = Assert.Single(DocumentReader.SplitMarkdown("---\ntitle: Draft\nStill writing this."));

        Assert.Null(part.Location);
        Assert.Contains("title: Draft", part.Text);
    }

    [Fact]
    public void Multi_line_title_is_ignored()
    {
        var part = Assert.Single(DocumentReader.SplitMarkdown("---\ntitle: |\n  Long title\n---\nBody."));

        Assert.Null(part.Location);
        Assert.Equal("Body.", part.Text);
    }

    [Fact]
    public void Html_table_rows_are_one_line_each_with_a_cells_paragraphs_kept_together()
    {
        var part = Assert.Single(DocumentReader.SplitHtml("""
            <table>
              <tr><th>Tier</th><th></th><th>Price</th></tr>
              <tr><td><p>Team</p><p>annual</p></td><td></td><td>$20</td></tr>
              <tr><td></td><td></td></tr>
            </table>
            """));

        Assert.Equal("Tier |  | Price\nTeam annual |  | $20", part.Text);
    }

    [Fact]
    public void Html_is_split_at_headings_without_scripts_styles_and_navigation()
    {
        var parts = DocumentReader.SplitHtml("""
            <!doctype html>
            <html>
            <head>
              <title>Travel policy</title>
              <style>.menu { color: red; }</style>
              <script>var tracking = "secret";</script>
            </head>
            <body>
              <header><a href="/">Company intranet</a></header>
              <nav><a href="/">Home</a> | <a href="/hr">HR</a></nav>
              <p>Book   trips
                 early.</p>
              <h2>Hotels</h2>
              <p>Use the <b>travel</b> portal&nbsp;only.</p>
              <ul><li>Up to 220 EUR in Paris</li><li>Up to 150 EUR elsewhere</li></ul>
              <h4>Exceptions</h4>
              <p>Ask your manager.</p>
              <footer>© 2026 Company</footer>
            </body>
            </html>
            """);

        Assert.Collection(
            parts,
            part =>
            {
                Assert.Equal("Travel policy", part.Location);
                Assert.Equal("Book trips early.", part.Text);
            },
            part =>
            {
                Assert.Equal("Hotels", part.Location);
                Assert.Equal(
                    "Hotels\n\nUse the travel portal only.\n\n- Up to 220 EUR in Paris\n- Up to 150 EUR elsewhere\n\nExceptions\n\nAsk your manager.",
                    part.Text);
            });

        var all = string.Join("\n", parts.Select(p => p.Text));
        Assert.DoesNotContain("tracking", all);
        Assert.DoesNotContain("color", all);
        Assert.DoesNotContain("intranet", all);
        Assert.DoesNotContain("Home", all);
        Assert.DoesNotContain("2026", all);
    }

    [Fact]
    public void Html_article_header_is_kept_because_it_holds_the_title()
    {
        var part = Assert.Single(DocumentReader.SplitHtml(
            "<body><header>Site name</header><main><article><header><h1>Release notes</h1></header><p>Faster search.</p></article></main></body>"));

        Assert.Equal("Release notes", part.Location);
        Assert.Equal("Release notes\n\nFaster search.", part.Text);
    }

    [Fact]
    public void Html_code_blocks_keep_their_line_breaks()
    {
        var part = Assert.Single(DocumentReader.SplitHtml(
            "<h1>Install</h1><pre><code>dotnet tool install\n  --global DocsRagMcp</code></pre><p>Then restart.</p>"));

        Assert.Equal("Install\n\ndotnet tool install\n  --global DocsRagMcp\n\nThen restart.", part.Text);
    }

    [Fact]
    public void Html_main_element_is_read_without_the_rest_of_the_page()
    {
        var part = Assert.Single(DocumentReader.SplitHtml("""
            <body>
              <a href="#main">Skip to main content</a>
              <div class="sidebar"><a href="/a">Getting started</a><a href="/b">Reference</a></div>
              <main id="main">
                <h1>Tools</h1>
                <div role="search">Search the docs</div>
                <p aria-hidden="true">Decorative text</p>
                <p>Servers expose tools.</p>
              </main>
              <div role="contentinfo">Privacy</div>
            </body>
            """));

        Assert.Equal("Tools", part.Location);
        Assert.Equal("Tools\n\nServers expose tools.", part.Text);
    }

    [Fact]
    public void Html_without_text_has_no_parts()
    {
        Assert.Empty(DocumentReader.SplitHtml("<html><head><title>Empty</title></head><body><script>run()</script></body></html>"));
    }

    [Fact]
    public void Org_headings_name_sections_and_title_names_the_preamble()
    {
        var parts = DocumentReader.SplitOrg("""
            #+title: Travel diary
            #+AUTHOR: Test
            Intro.
            * Travel
            ** TODO [#A] Book the hotel   :travel:work:
            *bold* text
            **** Details
            *** DONE Check in
            Arrived.
            """);

        Assert.Equal(["Travel diary", "Book the hotel", "Check in"], parts.Select(part => part.Location));
        Assert.Equal("Intro.", parts[0].Text);
        Assert.Contains("*bold* text\n**** Details", parts[1].Text);
    }

    [Fact]
    public void Latex_sections_split_and_title_names_the_preamble()
    {
        var parts = DocumentReader.SplitLatex("""
            \documentclass{article}
            \usepackage{amsmath}
            \title{Caching in practice}
            \begin{document}
            \maketitle
            We measured three caches. % a comment, not text
            \section{Setup}
            The tests ran on two machines.
            \subsection*{Hardware}
            Each had 16 GB of memory, so 50\% of it was free.
            \end{document}
            """);

        Assert.Equal(["Caching in practice", "Setup", "Hardware"], parts.Select(part => part.Location));
        Assert.Equal("We measured three caches.", parts[0].Text);
        Assert.Equal("Setup\nThe tests ran on two machines.", parts[1].Text);
        Assert.Equal("Hardware\nEach had 16 GB of memory, so 50\\% of it was free.", parts[2].Text);
    }

    [Fact]
    public void Latex_comments_go_but_escaped_percent_and_nested_title_braces_stay()
    {
        var parts = DocumentReader.SplitLatex("""
            \begin{document}
            Keep 50\% of it. % drop this
            % \section{Commented out}
            \section{The \emph{fast} path}
            Body.
            \end{document}
            """);

        Assert.Equal("Keep 50\\% of it.", parts[0].Text);
        Assert.Equal(["The \\emph{fast} path"], parts.Skip(1).Select(part => part.Location));
        Assert.Equal("The \\emph{fast} path\nBody.", parts[1].Text);
    }

    [Fact]
    public void Latex_without_a_document_environment_reads_from_the_start()
    {
        var parts = DocumentReader.SplitLatex("""
            \chapter{Intro}
            First.
            \subsection{More}
            Second.
            """);

        Assert.Equal(["Intro", "More"], parts.Select(part => part.Location));
        Assert.Equal("Intro\nFirst.", parts[0].Text);
        Assert.Equal("More\nSecond.", parts[1].Text);
    }

    [Theory]
    [InlineData("src csharp", "example", "src")]
    [InlineData("example", "src", "example")]
    public void Org_blocks_preserve_heading_and_keyword_lines(string start, string other, string end)
    {
        var parts = DocumentReader.SplitOrg(
            $"* Notes\n#+begin_{start}\n#+end_{other}\n* Literal\n#+TITLE: literal\n#+END_{end}\n** Next\nBody.");

        Assert.Equal(["Notes", "Next"], parts.Select(part => part.Location));
        Assert.Contains("* Literal\n#+TITLE: literal", parts[0].Text);
    }

    [Fact]
    public void AsciiDoc_is_split_at_headings()
    {
        var parts = DocumentReader.SplitAsciiDoc("Intro text.\n\n= Install\nRun the installer.\n\n== Windows\nUse winget.\n\n=== Details\nSmall print.\n");

        Assert.Collection(
            parts,
            part =>
            {
                Assert.Null(part.Location);
                Assert.Equal("Intro text.", part.Text);
            },
            part =>
            {
                Assert.Equal("Install", part.Location);
                Assert.Contains("Run the installer.", part.Text);
            },
            part =>
            {
                Assert.Equal("Windows", part.Location);
                Assert.Contains("Use winget.", part.Text);
            },
            part =>
            {
                Assert.Equal("Details", part.Location);
                Assert.Contains("Small print.", part.Text);
            });
    }

    [Fact]
    public void AsciiDoc_deeper_headings_stay_as_text()
    {
        var part = Assert.Single(DocumentReader.SplitAsciiDoc("= Guide\nSome text.\n\n==== Deep\nMore text."));

        Assert.Equal("Guide", part.Location);
        Assert.Contains("==== Deep", part.Text);
        Assert.Contains("More text.", part.Text);
    }

    [Theory]
    [InlineData("----")]
    [InlineData("....")]
    public void AsciiDoc_lines_inside_listing_and_literal_blocks_are_not_headings(string fence)
    {
        var part = Assert.Single(DocumentReader.SplitAsciiDoc($"= Guide\n{fence}\n= Not a heading\n{fence}\nReal text."));

        Assert.Equal("Guide", part.Location);
        Assert.Contains("= Not a heading", part.Text);
        Assert.Contains("Real text.", part.Text);
    }

    [Fact]
    public void RestructuredText_is_split_at_underlined_headings()
    {
        var parts = DocumentReader.SplitRestructuredText("Intro text.\n\nInstall\n=======\n\nRun the installer.\n\nWindows\n-------\n\nUse winget.\n");

        Assert.Collection(
            parts,
            part =>
            {
                Assert.Null(part.Location);
                Assert.Equal("Intro text.", part.Text);
            },
            part =>
            {
                Assert.Equal("Install", part.Location);
                Assert.Contains("Run the installer.", part.Text);
            },
            part =>
            {
                Assert.Equal("Windows", part.Location);
                Assert.Contains("Use winget.", part.Text);
            });
    }

    [Fact]
    public void RestructuredText_overlined_headings_split_too()
    {
        var part = Assert.Single(DocumentReader.SplitRestructuredText("=======\nInstall\n=======\n\nRun the installer."));

        Assert.Equal("Install", part.Location);
        Assert.Contains("Run the installer.", part.Text);
    }

    [Fact]
    public void RestructuredText_heading_level_comes_from_first_appearance()
    {
        var parts = DocumentReader.SplitRestructuredText(
            "One\n===\n\ntext one\n\nTwo\n---\n\ntext two\n\nThree\n~~~~~\n\ntext three\n\nFour\n^^^^\n\ntext four\n");

        Assert.Collection(
            parts,
            part => Assert.Equal("One", part.Location),
            part => Assert.Equal("Two", part.Location),
            part =>
            {
                // "^" is the fourth underline style in the file, so "Four" is not a heading:
                // it stays as text in the "Three" part.
                Assert.Equal("Three", part.Location);
                Assert.Contains("Four", part.Text);
                Assert.Contains("text four", part.Text);
            });
    }

    [Fact]
    public void AsciiDoc_block_ends_only_at_the_delimiter_that_opened_it()
    {
        var parts = DocumentReader.SplitAsciiDoc(
            "= Guide\n\nIntro\n\n....\nliteral\n----\n= Not a heading\n....\n\n== Setup\n\nInstall it.\n");

        Assert.Equal(["Guide", "Setup"], parts.Select(part => part.Location));
        Assert.Contains("= Not a heading", parts[0].Text);
    }

    [Fact]
    public void RestructuredText_short_underline_is_not_a_heading()
    {
        var part = Assert.Single(DocumentReader.SplitRestructuredText("Install\n==\n\nRun the installer."));

        Assert.Null(part.Location);
        Assert.Contains("Install\n==", part.Text);
        Assert.Contains("Run the installer.", part.Text);
    }

    [Theory]
    [InlineData("guide.rst", "Intro.\n\nInstall\n=======\n\nRun it.\n", "Install")]
    [InlineData("guide.adoc", "Intro.\n\n= Install\nRun it.\n", "Install")]
    [InlineData("guide.ORG", "Intro.\n\n* Install\nRun it.\n", "Install")]
    public void Structured_text_files_are_split_at_headings(string fileName, string content, string location)
    {
        using var folder = new TempFolder();
        var path = folder.Write(fileName, content);

        Assert.True(DocumentReader.IsSupported(path));
        var parts = DocumentReader.Read(path);

        Assert.Collection(
            parts,
            part => Assert.Null(part.Location),
            part => Assert.Equal(location, part.Location));
    }

    [Theory]
    [InlineData("guide.html")]
    [InlineData("guide.HTM")]
    public void Html_files_are_read(string fileName)
    {
        using var folder = new TempFolder();
        var path = folder.Write(fileName, "<html><head><meta charset=\"utf-8\"><title>Guide</title></head><body><p>Café menu</p></body></html>");

        Assert.True(DocumentReader.IsSupported(path));
        var part = Assert.Single(DocumentReader.Read(path));
        Assert.Equal("Guide", part.Location);
        Assert.Equal("Café menu", part.Text);
    }

    [Fact]
    public void Pdf_is_read_page_by_page()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("policy.pdf");

        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText("Invoices are due in 30 days.", 12, new PdfPoint(25, 700), font);
        builder.AddPage(PageSize.A4).AddText("Refunds take five business days.", 12, new PdfPoint(25, 700), font);
        File.WriteAllBytes(path, builder.Build());

        var parts = DocumentReader.Read(path);

        Assert.Equal(["page 1", "page 2"], parts.Select(part => part.Location));
        Assert.Contains("Refunds take five business days.", parts[1].Text);
    }

    [Fact]
    public void Pdf_page_locations_follow_the_bookmarks()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("outline.pdf");

        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var number = 1; number <= 7; number++)
        {
            var page = builder.AddPage(PageSize.A4);
            if (number != 6)
            {
                page.AddText($"Text on page {number}.", 12, new PdfPoint(25, 700), font);
            }
        }

        builder.Bookmarks = new Bookmarks([
            new UriBookmarkNode("External site", 0, "https://example.com/", []),
            Bookmark("Introduction", 2),
            Bookmark("Background", 2),
            Bookmark("Results", 4, [Bookmark("Details", 4, level: 1)]),
            Bookmark("Appendix", 6),
        ]);
        File.WriteAllBytes(path, builder.Build());

        var parts = DocumentReader.Read(path);

        Assert.Equal([
            "page 1",
            "Introduction (page 2)",
            "Background (page 3)",
            "Background (page 4)",
            "Details (page 5)",
            "Appendix (page 7)",
        ], parts.Select(part => part.Location));
        Assert.Equal(["Text on page 1.", "Text on page 2.", "Text on page 3.",
            "Text on page 4.", "Text on page 5.", "Text on page 7."], parts.Select(part => part.Text));

        static DocumentBookmarkNode Bookmark(string title, int page,
            IReadOnlyList<BookmarkNode>? children = null, int level = 0) =>
            new(title, level, new ExplicitDestination(page, ExplicitDestinationType.FitPage,
                ExplicitDestinationCoordinates.Empty), children ?? []);
    }

    [Theory]
    [InlineData("guide.md", true)]
    [InlineData("REPORT.PDF", true)]
    [InlineData("notes.txt", true)]
    [InlineData("notes.rst", true)]
    [InlineData("notes.adoc", true)]
    [InlineData("Program.cs", false)]
    [InlineData("contract.docx", true)]
    [InlineData("contract.doc", false)]
    public void Supported_file_types(string fileName, bool supported)
    {
        Assert.Equal(supported, DocumentReader.IsSupported(fileName));
    }

    [Fact]
    public void Latex_heading_keeps_text_on_its_line_and_skips_a_short_title()
    {
        var parts = DocumentReader.SplitLatex("""
            \section[Training]{Training the model}
            The model was trained twice.
            \subsection{Optimizer} We used the Adam optimizer.
            \subsection*{Schedule}\label{sec:schedule}
            Warmup first.
            """);

        Assert.Equal(["Training the model", "Optimizer", "Schedule"], parts.Select(part => part.Location));
        Assert.Equal("Optimizer\nWe used the Adam optimizer.", parts[1].Text);
        Assert.Equal("Schedule\n\\label{sec:schedule}\nWarmup first.", parts[2].Text);
    }

    [Fact]
    public void Pdf_bookmark_titles_are_one_line_and_untitled_bookmarks_are_skipped()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("titles.pdf");

        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var number = 1; number <= 2; number++)
        {
            builder.AddPage(PageSize.A4).AddText($"Text on page {number}.", 12, new PdfPoint(25, 700), font);
        }

        builder.Bookmarks = new Bookmarks([
            Bookmark("  Results\n  and discussion ", 1),
            Bookmark(" ", 2),
        ]);
        File.WriteAllBytes(path, builder.Build());

        Assert.Equal(["Results and discussion (page 1)", "Results and discussion (page 2)"],
            DocumentReader.Read(path).Select(part => part.Location));

        static DocumentBookmarkNode Bookmark(string title, int page) =>
            new(title, 0, new ExplicitDestination(page, ExplicitDestinationType.FitPage,
                ExplicitDestinationCoordinates.Empty), []);
    }

    [Fact]
    public void Pdf_page_that_starts_with_a_section_is_named_after_it()
    {
        using var folder = new TempFolder();
        var path = folder.Combine("sections.pdf");

        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var pages = Enumerable.Range(0, 4).Select(_ => builder.AddPage(PageSize.A4)).ToList();
        // Page 1 starts with Setup and has Usage further down. Page 2 starts with Support. Page 3
        // continues Limits, from the middle of page 2, before Notes starts. Page 4 has a running
        // header above Contact, so it can't tell that Contact starts the page.
        Heading(pages[0], "Setup", 700);
        Heading(pages[0], "Usage", 400);
        Heading(pages[1], "Support", 700);
        Heading(pages[1], "Limits", 400);
        pages[2].AddText("More limits.", 12, new PdfPoint(25, 700), font);
        Heading(pages[2], "Notes", 400);
        pages[3].AddText("Company handbook", 9, new PdfPoint(25, 800), font);
        Heading(pages[3], "Contact", 700);

        builder.Bookmarks = new Bookmarks([
            Bookmark("Setup", 1, 700), Bookmark("Usage", 1, 400),
            Bookmark("Support", 2, 700), Bookmark("Limits", 2, 400),
            Bookmark("Notes", 3, 400),
            Bookmark("Contact", 4, 700),
        ]);
        File.WriteAllBytes(path, builder.Build());

        Assert.Equal(["Setup (page 1)", "Support (page 2)", "Limits (page 3)", "Notes (page 4)"],
            DocumentReader.Read(path).Select(part => part.Location));

        void Heading(PdfPageBuilder page, string title, double y)
        {
            page.AddText(title, 14, new PdfPoint(25, y), font);
            page.AddText($"About {title.ToLowerInvariant()}.", 12, new PdfPoint(25, y - 20), font);
        }

        // A bookmark points a little above its heading's text, as LibreOffice and LaTeX do.
        static DocumentBookmarkNode Bookmark(string title, int page, double y) =>
            new(title, 0, new ExplicitDestination(page, ExplicitDestinationType.XyzCoordinates,
                new ExplicitDestinationCoordinates(25, y + 16)), []);
    }

    [Theory]
    // TeX shrinks the spaces of a justified line to about 17% of the font size.
    [InlineData(0.17, "Where the projections are")]
    [InlineData(0.25, "Where the projections are")]
    // Kerning inside a word.
    [InlineData(0.05, "Wheretheprojectionsare")]
    public void Pdf_word_spaces_are_found_in_tightly_justified_lines(double wordGap, string expected)
    {
        using var folder = new TempFolder();
        var parts = DocumentReader.Read(BuildPdf(folder, (page, font) =>
        {
            var x = 50d;
            foreach (var word in new[] { "Where", "the", "projections", "are" })
            {
                var letters = page.AddText(word, 10, new PdfPoint(x, 700), font);
                x = letters[^1].EndBaseLine.X + wordGap * 10;
            }
        }));

        Assert.Equal(expected, Assert.Single(parts).Text);
    }

    [Fact]
    public void Pdf_letter_spaced_words_are_not_split()
    {
        using var folder = new TempFolder();
        var parts = DocumentReader.Read(BuildPdf(folder, (page, font) =>
        {
            var x = 50d;
            foreach (var word in new[] { "ONLINE", "VERSION" })
            {
                foreach (var character in word)
                {
                    var letters = page.AddText(character.ToString(), 10, new PdfPoint(x, 700), font);
                    x = letters[0].EndBaseLine.X + 1.8;
                }

                x += 2.5;
            }
        }));

        Assert.Equal("ONLINE VERSION", Assert.Single(parts).Text);
    }

    [Theory]
    // Letter-spaced as Chromium prints it: the kerned pairs TO, TA and VA are closer than the other
    // letters, so the gap next to them is wider than its narrower neighbour.
    [InlineData(new[] { "TOTAL", "VALUE" }, "TOTAL VALUE")]
    // No other gap on the line to compare with.
    [InlineData(new[] { "NO" }, "NO")]
    public void Pdf_letter_spaced_words_with_kerning_are_not_split(string[] words, string expected)
    {
        string[] kernedPairs = ["TO", "TA", "VA"];
        using var folder = new TempFolder();
        var parts = DocumentReader.Read(BuildPdf(folder, (page, font) =>
        {
            var x = 50d;
            foreach (var word in words)
            {
                for (var i = 0; i < word.Length; i++)
                {
                    if (i > 0 && kernedPairs.Contains(word[(i - 1)..(i + 1)]))
                    {
                        x -= 1;
                    }

                    var letters = page.AddText(word[i].ToString(), 10, new PdfPoint(x, 700), font);
                    x = letters[0].EndBaseLine.X + 1.5;
                }

                x += 2.5;
            }
        }));

        Assert.Equal(expected, Assert.Single(parts).Text);
    }

    [Fact]
    public void Pdf_paragraphs_are_separated_by_a_blank_line()
    {
        using var folder = new TempFolder();
        var parts = DocumentReader.Read(BuildPdf(folder, (page, font) =>
        {
            page.AddText("First line of a paragraph.", 10, new PdfPoint(50, 700), font);
            page.AddText("Second line of it.", 10, new PdfPoint(50, 688), font);
            page.AddText("A new paragraph after a gap.", 10, new PdfPoint(50, 660), font);
        }));

        Assert.Equal("First line of a paragraph.\nSecond line of it.\n\nA new paragraph after a gap.", Assert.Single(parts).Text);
    }

    private static string BuildPdf(TempFolder folder, Action<PdfPageBuilder, PdfDocumentBuilder.AddedFont> draw)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.TimesRoman);
        draw(builder.AddPage(PageSize.A4), font);
        var path = folder.Combine("built.pdf");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }
}
