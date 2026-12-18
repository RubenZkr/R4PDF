using R4PDF.Models;
using R4PDF.Models.Elements;
using R4PDF.Parsing;
using R4PDF.Rendering;

namespace R4PDF.Tests;

/// <summary>{pageNumber} and {pageCount} in body paragraphs of an auto-paginated page.</summary>
public class PagePlaceholderTests
{
    private static PdfTemplate Template(int paragraphs, string content)
    {
        return new PdfTemplate
        {
            Settings = new PageSettings { AutoPagination = new AutoPaginationSettings { Enabled = true } },
            Pages =
            {
                new PageDefinition
                {
                    Body = new SectionDefinition
                    {
                        Elements = Enumerable.Range(0, paragraphs)
                            .Select(i => (PdfElement)new ParagraphElement { Content = $"{i}: {content}", FontSize = 20 })
                            .ToList()
                    }
                }
            }
        };
    }

    private static List<PageDefinition> Paginate(PdfTemplate template)
    {
        return PdfGenerator.MaterializeAutoPaginatedPages(template, new PageRenderer(new StyleResolver(template.Styles)));
    }

    [Fact]
    public void BodyParagraphs_ShowTheirOwnPageAndTheFinalPageCount()
    {
        // Enough paragraphs for more than nine pages, so the count found differs from the first guess
        // in its number of digits too.
        var pages = Paginate(Template(400, "pagina {pageNumber} van {pageCount}"));

        Assert.True(pages.Count > 9, $"expected more than nine pages, got {pages.Count}");
        for (var i = 0; i < pages.Count; i++)
        {
            var paragraphs = pages[i].Body.Elements.OfType<ParagraphElement>().ToList();
            Assert.NotEmpty(paragraphs);
            Assert.All(paragraphs, paragraph =>
                Assert.EndsWith($"pagina {i + 1} van {pages.Count}", paragraph.Content));
        }
    }

    [Fact]
    public void PageNumberAlone_IsFilledInPerPage()
    {
        var pages = Paginate(Template(150, "p. {pageNumber}"));

        Assert.True(pages.Count > 2);
        Assert.EndsWith($"p. {pages.Count}", ((ParagraphElement)pages[^1].Body.Elements[^1]).Content);
    }

    [Fact]
    public void GeneratedPdf_StillHasThePagesOfTheLayout()
    {
        var template = Template(400, "pagina {pageNumber} van {pageCount}");
        var expected = Paginate(Template(400, "pagina {pageNumber} van {pageCount}")).Count;

        using var document = PdfSharpCore.Pdf.IO.PdfReader.Open(new MemoryStream(new PdfGenerator().Generate(template)),
            PdfSharpCore.Pdf.IO.PdfDocumentOpenMode.Import);

        Assert.Equal(expected, document.PageCount);
    }
}
