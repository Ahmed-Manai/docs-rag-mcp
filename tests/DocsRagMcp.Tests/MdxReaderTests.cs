using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class MdxReaderTests
{
    [Fact]
    public void MdxReadsTabLabelsAndProseWithoutTheComponentSyntax()
    {
        var mdx = """
            ---
            title: Installation
            ---

            import Tabs from '@theme/Tabs';
            import TabItem from '@theme/TabItem';

            # Installation

            <Tabs groupId="os">
              <TabItem value="win" label="Windows">

            Run the installer from the releases page.

              </TabItem>
              <TabItem value="mac" label="macOS">

            Install it with Homebrew: `brew install example`.

              </TabItem>
            </Tabs>

            {/* Keep this in sync with the release notes. */}

            ```js
            import { connect } from 'example';
            ```

            <details>
            <summary>Extra information</summary>
            </details>
            """;

        var part = Assert.Single(Read(mdx, ".MDX"));
        Assert.Equal("Installation", part.Location);
        Assert.DoesNotContain("import Tabs", part.Text);
        Assert.DoesNotContain("<TabItem", part.Text);
        Assert.DoesNotContain("</TabItem", part.Text);
        Assert.DoesNotContain("<Tabs", part.Text);
        Assert.DoesNotContain("Keep this in sync", part.Text);
        Assert.Contains("Windows\n", part.Text);
        Assert.Contains("macOS\n", part.Text);
        Assert.Contains("Run the installer from the releases page.", part.Text);
        Assert.Contains("Install it with Homebrew: `brew install example`.", part.Text);
        Assert.Contains("import { connect } from 'example';", part.Text);
        Assert.Contains("<details>", part.Text);
        Assert.Contains("<summary>Extra information</summary>", part.Text);
    }

    [Fact]
    public void MdxPreservesLongFencesAndOtherLiteralContent()
    {
        var mdx = """
            ---
            title: Guide
            ---
            export const data = 1;
            <Admonition title="Be careful > 1" />
            <Notice title='Heads up' enabled />
            <Example label="Test" />
            <Component value="ignored" />
            {/* remove me */}
            Important caveat.

            importable packages
            Export reports
            <Demo>inline text</Demo>
            before {/* keep inline */} after

            ````mdx
            ```
            export const example = 5;
            <Example label="visible" />
            {/* visible */}
            ~~~
            # not a heading
            ````
            ~~~jsx
            import Example from './example';
            <Example />
            ~~~

            # Next section
            Done.
            """;

        var parts = Read(mdx, ".mdx");
        Assert.Equal(2, parts.Count);
        var first = parts[0];
        Assert.Equal("Guide", first.Location);
        Assert.Contains("Be careful > 1\n", first.Text);
        Assert.Contains("Heads up\n", first.Text);
        Assert.Contains("Test\n", first.Text);
        Assert.DoesNotContain("<Component", first.Text);
        Assert.DoesNotContain("export const data", first.Text);
        Assert.DoesNotContain("remove me", first.Text);
        Assert.Contains("importable packages", first.Text);
        Assert.Contains("Export reports", first.Text);
        Assert.Contains("<Demo>inline text</Demo>", first.Text);
        Assert.Contains("before {/* keep inline */} after", first.Text);
        Assert.Contains("export const example = 5;\n<Example label=\"visible\" />\n{/* visible */}", first.Text);
        Assert.Contains("# not a heading", first.Text);
        Assert.Contains("import Example from './example';\n<Example />", first.Text);
        Assert.Equal(new DocumentPart("# Next section\nDone.", "Next section"), parts[1]);
    }

    [Theory]
    [InlineData(".md")]
    [InlineData(".markdown")]
    public void MarkdownRetainsImportAndComponentLines(string extension)
    {
        const string markdown = "# Example\nimport example from 'example';\n<Example />";
        Assert.Equal(new DocumentPart(markdown, "Example"), Assert.Single(Read(markdown, extension)));
    }

    private static IReadOnlyList<DocumentPart> Read(string text, string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllText(path, text);
            Assert.True(DocumentReader.IsSupported(path));
            return DocumentReader.Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_heading_id_comment_is_left_out_of_the_heading()
    {
        var part = Assert.Single(DocumentReader.SplitMdx("## Deploy {/* #deploy */}\n\nRun the deploy command."));

        Assert.Equal("Deploy", part.Location);
        Assert.Equal("## Deploy\n\nRun the deploy command.", part.Text);
    }

    [Fact]
    public void An_mdx_code_block_fence_is_read_as_mdx()
    {
        const string mdx = """
            # Install

            ```mdx-code-block
            import Tabs from '@theme/Tabs';

            <Tabs>
            <TabItem value="npm" label="npm">
            ```

            Run npm install.

            ```mdx-code-block
            </TabItem>
            </Tabs>
            ```

            ```bash
            npm install
            ```
            """;

        var text = Assert.Single(DocumentReader.SplitMdx(mdx)).Text;

        Assert.DoesNotContain("mdx-code-block", text);
        Assert.DoesNotContain("import Tabs", text);
        Assert.DoesNotContain("<Tab", text);
        Assert.Contains("npm\n", text);
        Assert.Contains("Run npm install.", text);
        Assert.Contains("```bash\nnpm install\n```", text.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void An_mdx_code_block_shown_inside_a_longer_fence_is_kept()
    {
        const string mdx = """
            # Example

            `````text
            ````mdx-code-block
            import Tabs from '@theme/Tabs';
            ````
            `````
            """;

        var text = Assert.Single(DocumentReader.SplitMdx(mdx)).Text;

        Assert.Contains("````mdx-code-block\nimport Tabs from '@theme/Tabs';", text.ReplaceLineEndings("\n"));
    }
}
