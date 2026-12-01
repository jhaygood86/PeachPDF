using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachPDF;

namespace PeachBrackets.Engine.Tests.TestSupport
{
    /// <summary>
    /// Builds the declarative showcases the site shows (the very code the harness runs, linked from it) and hands back what each page's box tree looks like once it is laid
    /// out, by watching <see cref="PdfGenerator"/> make the pages.
    /// </summary>
    internal static class DeclarativeShowcaseRunner
    {
        /// <summary>The declarative showcases, by slug.</summary>
        public static readonly IReadOnlyDictionary<string, Func<PdfGenerator, Task<PeachPdfDocument>>> Showcases = new Dictionary<string, Func<PdfGenerator, Task<PeachPdfDocument>>>
        {
            ["zugferd_factur_x_invoice"] = gen => ZugferdInvoiceShowcase.BuildAsync(gen, xRechnung: false),
            ["zugferd_xrechnung_invoice"] = gen => ZugferdInvoiceShowcase.BuildAsync(gen, xRechnung: true),
            ["file_layers"] = DeclarativeShowcases.FileLayers,
            ["document_merge"] = DeclarativeShowcases.MergedReports,
            ["barcodes"] = DeclarativeShowcases.Barcodes,
            ["page_labels"] = DeclarativeShowcases.PageLabels,
            ["document_append_pdf"] = DeclarativeShowcases.DocumentAppendPdf,
            ["declarative_api"] = DeclarativeShowcases.DeclarativeApi,
            ["declarative_sectioned_page_numbers"] = DeclarativeShowcases.SectionedPageNumbers,
            ["declarative_stylesheet_and_html"] = DeclarativeShowcases.StylesheetAndHtml,
            ["declarative_transforms_and_flow"] = DeclarativeShowcases.TransformsAndFlow,
        };

        public static IEnumerable<object[]> Slugs() => Showcases.Keys.Select(slug => new object[] { slug });

        /// <summary>Builds a showcase and returns the dump of each declarative page it laid out, in order.</summary>
        /// <param name="slug">the showcase</param>
        /// <param name="fromDom">whether the pages are made from the DOM the builders keep beside their boxes</param>
        public static async Task<List<(string Style, string Geometry)>> DumpAsync(string slug, bool fromDom = false)
        {
            var pages = new List<(string Style, string Geometry)>();
            var style = "";
            var generator = new PdfGenerator();
            var savedObserver = PdfGenerator.DeclarativePageObserver.Value;
            PdfGenerator.DeclarativePageObserver.Value = (document, laidOut) =>
            {
                var root = document.Container.Root!;

                // What the page is made of, before layout writes the sizes it resolved into the styles; then where layout put each box.
                if (laidOut)
                    pages.Add((style, DeclarativeBoxDump.Geometry(root)));
                else
                    style = DeclarativeBoxDump.Style(root);
            };

            try
            {
                await Showcases[slug](generator);
            }
            finally
            {
                PdfGenerator.DeclarativePageObserver.Value = savedObserver;
            }

            return pages;
        }
    }
}
