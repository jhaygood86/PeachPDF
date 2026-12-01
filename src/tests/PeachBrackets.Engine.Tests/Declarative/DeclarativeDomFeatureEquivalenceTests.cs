using PeachDrawing.Core;
using PeachPDF;
using PeachPDF.Layout;
using Xunit;

namespace PeachBrackets.Engine.Tests.Declarative
{
    /// <summary>
    /// What the showcases do not reach of the builders: each of these pages uses a few more of them, and is made from the builders' boxes and from the DOM they keep, and the
    /// two are compared as the showcases are (see <see cref="DeclarativeDomEquivalenceTests"/>).
    /// </summary>
    public partial class DeclarativeDomEquivalenceTests
    {
        // A 1x1 PNG.
        private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        private static async Task AssertSameAsync(Func<PdfGenerator, Task<PeachPdfDocument>> build)
        {
            var differences = await CompareAsync(build);
            Assert.True(differences.Count == 0, string.Join("\n", differences.Take(80)));
        }

        [Fact]
        public Task APageInARightToLeftLanguageWithAnAutoDirection() => AssertSameAsync(gen => gen.CreateDocument(doc => doc.Page(page =>
        {
            page.Size(300, 300);
            page.Margin(20);
            page.Background(PdfColor.FromHex("#FFF8E7"));
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(text => text.FontSize(12).FontColor(PdfColor.FromHex("#333333")));
            page.Content(container => container.Column(column =>
            {
                column.Item().Text(t => t.Span("مرحبا بالعالم").Direction(PdfTextDirection.Auto));
                column.Item().Text(t =>
                {
                    t.Span("Hello ").Direction(PdfTextDirection.Auto);
                    t.Span("שלום").Direction(PdfTextDirection.Auto);
                });
                column.Item().Direction(PdfTextDirection.Auto).Text("שלום world");
            }));
        })));

        [Fact]
        public Task BookmarksLinksAndPictures() => AssertSameAsync(gen => gen.CreateDocument(doc => doc.Page(page =>
        {
            page.Size(300, 300);
            page.Margin(20);
            page.Content(container => container.Column(column =>
            {
                column.Spacing(8);
                column.Item().Bookmark("Chapter one").Text("One");
                column.Item().Bookmark("Section 1.1", 2).Text("One point one");
                column.Item().Hyperlink("https://peachpdf.net/").Text("A link");
                column.Item().Width(40).Height(40).Image(Png);
                column.Item().Width(60).Svg("<svg xmlns='http://www.w3.org/2000/svg' width='60' height='30'><rect width='60' height='30' fill='#c33'/></svg>");
                column.Item().Width(80).Height(40).Image(size => Png);
                column.Item().Row(row =>
                {
                    row.Spacing(6);
                    row.Item().Grow().Background(PdfColor.FromHex("#DDEEFF")).Padding(4).Text("Left");
                    row.Item().Grow(2).Background(PdfColor.FromHex("#FFEEDD")).Padding(4).AlignRight().Text("Right");
                });
            }));
        })));

        [Fact]
        public Task ListsColumnsAndClampedText() => AssertSameAsync(gen => gen.CreateDocument(doc => doc.Page(page =>
        {
            page.Size(300, 400);
            page.Margin(20);
            page.Content(container => container.Column(column =>
            {
                column.Spacing(8);
                column.Item().OrderedList(list =>
                {
                    list.Item().Text("First");
                    list.Item().Text("Second");
                    list.Item().Text(t => { t.Span("Third ").Bold(); t.Span("item").Italic(); });
                });
                column.Item().UnorderedList(list =>
                {
                    list.Item().Text("Square");
                    list.Item().Text("Marker");
                }, PdfListMarkerType.Square);
                column.Item().ClampLines(2, "...").Text("A paragraph that is long enough to wrap onto more lines than the two the clamp allows, so the last one is cut and an ellipsis ends it.");
                column.Item().MultiColumn(m =>
                {
                    m.Columns(2).Spacing(10);
                    m.Content().Column(c => { for (var i = 1; i <= 6; i++) c.Item().Text("Item " + i); });
                });
                column.Item().Opacity(0.5).ZIndex(3).Padding(4).Background(PdfColor.FromHex("#CCCCCC")).Text("Faded");
                column.Item().Table(table =>
                {
                    table.Columns(columns => { columns.RelativeColumn(1); columns.RelativeColumn(2); });
                    table.Header(header => { header.Cell().Text("A"); header.Cell().Text("B"); });
                    table.Row(row => { row.Cell().Text("a1"); row.Cell().Text("b1"); });
                    table.Footer(footer => { footer.Cell().Text("f"); footer.Cell().Text("g"); });
                });
            }));
        })));

        [Fact]
        public async Task AStyleSheetWithPositionedBoxesDisplayContentsTagsAndIds()
        {
            await AssertSameAsync(async gen =>
            {
                var sheet = await gen.ParseStyleSheet("""
                    h1 { padding-top: 3pt; background-color: #EEEEEE }
                    #special { border-top: 2pt solid #C33333 }
                    .abs { position: absolute; display: inline; left: 20pt; top: 150pt; width: 80pt; background-color: #BBDDBB }
                    .transparent { display: contents }
                    .strong { padding-left: 6pt; background-color: #DDDDEE }
                    @page { margin: 24pt }
                    """);
                return await gen.CreateDocument(doc =>
                {
                    doc.Stylesheet(sheet);
                    doc.Page(page =>
                    {
                        page.Size(300, 300);
                        page.Content(container => container.Column(column =>
                        {
                            column.Item().Tag("h1").Text("Title");
                            column.Item().Id("special").Padding(4).Text("Special");
                            column.Item().Class("abs").Text("Out of flow");
                            column.Item().Class("transparent").Column(inner =>
                            {
                                inner.Item().Text("Inside display contents A");
                                inner.Item().Text("Inside display contents B");
                            });
                            column.Item().Class("strong").Text(t => { t.Span("Plain "); t.Span("nested").Italic(); });
                        }));
                    });
                });
            });
        }

        [Fact]
        public Task HeadersFootersAndSectionsAcrossPages() => AssertSameAsync(gen => gen.CreateDocument(doc =>
        {
            doc.Page(page =>
            {
                page.Size(200, 150);
                page.Margin(20);
                page.Header(h => h.Text(t => t.Span("Head").Bold()));
                page.Footer(f => f.Text(t => { t.CurrentPageNumber(); t.Span("/"); t.TotalPages(); }));
                page.Content(container => container.Column(column =>
                {
                    for (var i = 0; i < 12; i++)
                        column.Item().Text("Line " + i);
                }));
            });
            doc.Page(page =>
            {
                page.Size(200, 150);
                page.Margin(20);
                page.Content(container => container.Text("Second section"));
            });
        }));
    }
}
