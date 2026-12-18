using System.Text;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf.IO;
using R4PDF.Exceptions;
using R4PDF.Models;
using R4PDF.Models.Elements;
using R4PDF.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace R4PDF.Tests;

/// <summary>
///     Images read once and stored once, the layout pass of auto-pagination, word wrapping by summed
///     widths, and writing to a file: faster and leaner, with the same result.
/// </summary>
public class RenderingEfficiencyTests
{
    private readonly PdfGenerator _generator = new();

    private static string PngDataUri(int width, int height, byte shade = 40)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(shade, 80, 160, 255));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
    }

    private static string JpegDataUri(int width, int height)
    {
        using var image = new Image<Rgb24>(width, height, new Rgb24(200, 190, 180));
        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream);
        return "data:image/jpeg;base64," + Convert.ToBase64String(stream.ToArray());
    }

    /// <summary>The image objects in a PDF; PdfSharpCore writes their dictionaries uncompressed.</summary>
    private static int CountImages(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var count = 0;
        for (var index = text.IndexOf("/Subtype /Image", StringComparison.Ordinal); index >= 0;
             index = text.IndexOf("/Subtype /Image", index + 1, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static PdfTemplate ReportWithLogo(string logo, int rows, string orientation = "Portrait")
    {
        return new PdfTemplate
        {
            Settings = new PageSettings
            {
                Orientation = orientation,
                AutoPagination = new AutoPaginationSettings { Enabled = true }
            },
            Pages =
            {
                new PageDefinition
                {
                    Header = new SectionDefinition { Elements = { new ImageElement { Source = logo, Width = "30mm" } } },
                    Body = new SectionDefinition
                    {
                        Elements =
                        {
                            new TableElement
                            {
                                Columns = { new TableColumn { Name = "Nr" }, new TableColumn { Name = "Omschrijving" } },
                                Rows = Enumerable.Range(0, rows)
                                    .Select(i => new TableRow { Cells = { i.ToString(), $"Regel {i}" }, Anchor = $"rij-{i}" })
                                    .ToList()
                            }
                        }
                    },
                    Footer = new SectionDefinition
                    {
                        Elements = { new TextElement { Text = "Pagina {pageNumber} van {pageCount}", FontSize = 8 } }
                    }
                }
            }
        };
    }

    [Fact]
    public void LogoInTheHeaderOfEveryPage_IsStoredOnce()
    {
        var result = _generator.GenerateWithLayout(ReportWithLogo(PngDataUri(300, 100), rows: 200));

        using var document = PdfReader.Open(new MemoryStream(result.Pdf), PdfDocumentOpenMode.Import);
        Assert.True(document.PageCount > 3, "the table runs over several pages");
        Assert.Equal(1, CountImages(result.Pdf));
    }

    [Fact]
    public void DistinctImages_AreEachStored_AndTheSameImageTwiceOnce()
    {
        var png = PngDataUri(40, 20);
        var jpeg = JpegDataUri(40, 20);
        var template = new PdfTemplate
        {
            Pages =
            {
                new PageDefinition
                {
                    Body = new SectionDefinition
                    {
                        Elements =
                        {
                            new ImageElement { Source = png },
                            new ImageElement { Source = jpeg },
                            new ImageElement { Source = png, Width = "20mm" },
                            new ImageElement { Source = PngDataUri(40, 20, shade: 90) }
                        }
                    }
                }
            }
        };

        Assert.Equal(3, CountImages(_generator.Generate(template)));
    }

    [Fact]
    public void ImageWithoutSize_TakesItsPixelSizeAt96Dpi()
    {
        var template = new PdfTemplate
        {
            Pages =
            {
                new PageDefinition
                {
                    Body = new SectionDefinition
                    {
                        Elements = { new ImageElement { Source = JpegDataUri(200, 100), Anchor = "foto" } }
                    }
                }
            }
        };

        var anchor = Assert.Single(_generator.GenerateWithLayout(template).Anchors);
        Assert.Equal(75, anchor.Height, 6);
    }

    [Fact]
    public void ImageFromAFile_IsRenderedAndStoredOnce()
    {
        var path = Path.Combine(Path.GetTempPath(), $"r4pdf-logo-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(path, Convert.FromBase64String(PngDataUri(120, 40).Split(',')[1]));
            var pdf = _generator.Generate(ReportWithLogo(path, rows: 120));
            Assert.Equal(1, CountImages(pdf));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingImageFile_FailsWithAClearError()
    {
        var template = new PdfTemplate
        {
            Pages = { new PageDefinition { Body = new SectionDefinition { Elements = { new ImageElement { Source = "/nope/missing.png" } } } } }
        };

        var error = Assert.Throws<PdfGenerationException>(() => _generator.Generate(template));
        Assert.IsType<FileNotFoundException>(error.InnerException);
    }

    [Fact]
    public void DataUriThatIsNoImage_Fails()
    {
        var template = new PdfTemplate
        {
            Pages =
            {
                new PageDefinition
                {
                    Body = new SectionDefinition
                    {
                        Elements = { new ImageElement { Source = "data:image/png;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes("no image")) } }
                    }
                }
            }
        };

        Assert.Throws<PdfGenerationException>(() => _generator.Generate(template));
    }

    [Fact]
    public void LongTable_EveryRowOnce_InOrder_AndTheTemplateUnchanged()
    {
        var template = ReportWithLogo(PngDataUri(30, 10), rows: 500);
        var table = (TableElement)template.Pages[0].Body.Elements[0];
        var rows = table.Rows.ToList();

        var anchors = _generator.GenerateWithLayout(template).Anchors.Where(a => a.Name.StartsWith("rij-")).ToList();

        Assert.Equal(Enumerable.Range(0, 500).Select(i => $"rij-{i}"), anchors.Select(a => a.Name));
        Assert.True(anchors.Zip(anchors.Skip(1)).All(pair => pair.First.PageIndex <= pair.Second.PageIndex));
        Assert.True(anchors[^1].PageIndex > 5);
        Assert.Equal(rows, table.Rows);
        Assert.Single(template.Pages);
    }

    [Theory]
    [InlineData("Portrait")]
    [InlineData("Landscape")]
    public void AutoPagination_LaysOutOnThePageSizeOfTheOrientation(string orientation)
    {
        var result = _generator.GenerateWithLayout(ReportWithLogo(PngDataUri(30, 10), rows: 300, orientation));

        using var document = PdfReader.Open(new MemoryStream(result.Pdf), PdfDocumentOpenMode.Import);
        var pageHeight = document.Pages[0].Height.Point;
        Assert.Equal(orientation == "Landscape", document.Pages[0].Width.Point > pageHeight);

        var rows = result.Anchors.Where(a => a.Name.StartsWith("rij-")).ToList();
        Assert.All(rows, row => Assert.True(row.Y + row.Height <= pageHeight, $"{row.Name} runs off the page"));

        // A body as tall as the page fills it: the lowest row on a full page is near the footer.
        var lowest = rows.Where(row => row.PageIndex == 0).Max(row => row.Y + row.Height);
        Assert.True(lowest > pageHeight - 120, $"the first page ends at {lowest} of {pageHeight}");
    }

    [Fact]
    public void Wrapping_GivesTheLinesOfMeasuringEveryLineWhole()
    {
        var random = new Random(7);
        var words = new[] { "a", "de", "het", "dossier", "rapportage", "W", "iii", "Bedrag:", "€12,50", "MMMM", "kort", "x-y" };
        var renderer = new ParagraphRenderer();
        using var gfx = XGraphics.CreateMeasureContext(new XSize(595, 842), XGraphicsUnit.Point, XPageDirection.Downwards);

        foreach (var fontWeight in new[] { "normal", "bold" })
        {
            var style = new ResolvedStyle { FontSize = 10, FontWeight = fontWeight };
            var font = style.ToXFont();

            for (var sample = 0; sample < 200; sample++)
            {
                var text = string.Join(" ", Enumerable.Range(0, 10 + random.Next(60)).Select(_ => words[random.Next(words.Length)]));
                var expected = WrapByWholeLines(gfx, text, font, 80 + random.Next(300));

                // Also widths exactly at the edge of a line, where a summed width could round either way.
                foreach (var width in new[] { 30d + random.Next(300), gfx.MeasureString(expected[0], font).Width })
                {
                    expected = WrapByWholeLines(gfx, text, font, width);
                    Assert.Equal(expected, Wrap(renderer, gfx, text, style, width));
                }
            }
        }
    }

    /// <summary>The lines of a paragraph, read from the part that fits when one line too few fits.</summary>
    private static List<string> Wrap(ParagraphRenderer renderer, XGraphics gfx, string text, ResolvedStyle style, double width)
    {
        var lineHeight = style.LineHeight * style.FontSize;
        var all = renderer.RenderWithContinuation(gfx, new ParagraphElement { Content = text }, style, 0, 0, width,
            double.MaxValue, true);
        var lineCount = (int)Math.Round(all.HeightUsed / lineHeight);
        if (lineCount == 1)
            return new List<string> { text };

        var split = renderer.RenderWithContinuation(gfx, new ParagraphElement { Content = text }, style, 0, 0, width,
            (lineCount - 0.5) * lineHeight, true);
        return split.RenderedPart!.Content.Split('\n').Append(split.Remainder!.Content).ToList();
    }

    /// <summary>
    ///     The wrapping of 1.2.0, which measured every candidate line as a whole: the reference the
    ///     summed widths must match line for line, long words broken inside included.
    /// </summary>
    private static List<string> WrapByWholeLines(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        bool Fits(string candidate) => gfx.MeasureString(candidate, font).Width <= maxWidth;
        var breakAfter = new[] { '_', '-', '/', '\\', '.', ',', ';', ':', '|', '@' };
        var lines = new List<string>();
        var currentLine = string.Empty;

        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var testLine = currentLine.Length == 0 ? word : $"{currentLine} {word}";
            if (Fits(testLine))
            {
                currentLine = testLine;
                continue;
            }

            if (currentLine.Length > 0)
                lines.Add(currentLine);

            var rest = word;
            while (!Fits(rest))
            {
                int low = 1, high = rest.Length;
                while (low < high)
                {
                    var middle = (low + high + 1) / 2;
                    if (Fits(rest[..middle])) low = middle;
                    else high = middle - 1;
                }

                var length = low;
                var separator = rest.LastIndexOfAny(breakAfter, length - 1);
                if (separator >= length / 2 && separator < rest.Length - 1)
                    length = separator + 1;

                lines.Add(rest[..length]);
                rest = rest[length..];
            }

            currentLine = rest;
        }

        if (currentLine.Length > 0)
            lines.Add(currentLine);
        return lines;
    }

    [Fact]
    public void TextMeasure_IsExactlyTheWidthOfMeasureString()
    {
        var random = new Random(11);
        const string characters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 .,;:-_/\\()€éëüßøÆ—“”漢字";
        using var gfx = XGraphics.CreateMeasureContext(new XSize(595, 842), XGraphicsUnit.Point, XPageDirection.Downwards);

        foreach (var family in new[] { FontFamilies.Helvetica, FontFamilies.Verdana, FontFamilies.Calibri })
        foreach (var style in new[] { XFontStyle.Regular, XFontStyle.Bold, XFontStyle.Italic, XFontStyle.BoldItalic })
        foreach (var size in new[] { 7.5, 10, 13.3 })
        {
            var font = new XFont(family, size, style);
            for (var sample = 0; sample < 50; sample++)
            {
                var text = new string(Enumerable.Range(0, 1 + random.Next(40))
                    .Select(_ => characters[random.Next(characters.Length)]).ToArray()) + (sample % 10 == 0 ? "😀" : "");
                Assert.Equal(gfx.MeasureString(text, font).Width, TextMeasure.Width(gfx, text, font));
            }

            Assert.Equal(gfx.MeasureString("a\tb\nlonger line", font).Width, TextMeasure.Width(gfx, "a\tb\nlonger line", font));
        }
    }

    [Fact]
    public void GenerateToFile_WritesThePdf_AndAFailureKeepsTheOldFile()
    {
        var directory = Directory.CreateTempSubdirectory("r4pdf-").FullName;
        try
        {
            var path = Path.Combine(directory, "rapport.pdf");
            _generator.GenerateToFile(ReportWithLogo(PngDataUri(30, 10), rows: 50), path);
            var written = File.ReadAllBytes(path);
            Assert.Equal("%PDF", Encoding.ASCII.GetString(written, 0, 4));

            var broken = new PdfTemplate
            {
                Pages = { new PageDefinition { Body = new SectionDefinition { Elements = { new ImageElement { Source = "/nope/missing.png" } } } } }
            };
            Assert.Throws<PdfGenerationException>(() => _generator.GenerateToFile(broken, path));

            Assert.Equal(written, File.ReadAllBytes(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
