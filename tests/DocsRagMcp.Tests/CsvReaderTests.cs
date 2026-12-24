using System.Text;
using DocsRagMcp.Ingestion;

namespace DocsRagMcp.Tests;

public sealed class CsvReaderTests
{
    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('\t')]
    public void SplitCsvReadsQuotedFieldsAndEmptyCells(char separator)
    {
        var csv = $""""
            City{separator}Address{separator}Notes
            Paris{separator}"12 rue de la Paix, 75002"{separator}"Badge at reception
            Ask for ""Hélène"""
            Tunis{separator}Les Berges du Lac{separator}
            """";
        var expected = """
            City | Address | Notes
            Paris | 12 rue de la Paix, 75002 | Badge at reception Ask for "Hélène"
            Tunis | Les Berges du Lac
            """;

        Assert.Equal(new DocumentPart(expected, null), Assert.Single(DocumentReader.SplitCsv(csv, separator)));
    }

    [Theory]
    [InlineData(".CSV", ';')]
    [InlineData(".tsv", '\t')]
    public void ReadDetectsTheSeparatorAndSkipsTheUtf8Bom(string extension, char separator)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllText(path, $"\"City, or region\"{separator}Address\r\nTunis{separator}Les Berges du Lac",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            Assert.True(DocumentReader.IsSupported(path));
            Assert.Equal(new DocumentPart("City, or region | Address\nTunis | Les Berges du Lac", null),
                Assert.Single(DocumentReader.Read(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SplitCsvReturnsNoPartsForEmptyInput()
    {
        Assert.Empty(DocumentReader.SplitCsv("", ','));
    }
}
