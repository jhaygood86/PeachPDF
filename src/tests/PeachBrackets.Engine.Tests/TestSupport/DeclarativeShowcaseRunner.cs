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
        public static async Task<List<(string Style, string Geometry)>> DumpAsync(string slug, bool? fromDom = null) =>
            (await BuildAsync(slug, fromDom)).Pages;

        /// <summary>Builds a showcase and returns the dump of each declarative page it laid out, and the content stream text of each page of the PDF it wrote.</summary>
        /// <param name="slug">the showcase</param>
        /// <param name="fromDom">whether the pages are made from the DOM the builders keep beside their boxes</param>
        /// <param name="comparable">whether the style dumps leave out what the two descriptions legitimately say differently (see <see cref="DeclarativeBoxDump.Style"/>)</param>
        public static Task<(List<(string Style, string Geometry)> Pages, List<string> Content)> BuildAsync(string slug, bool? fromDom, bool comparable = false) =>
            BuildAsync(Showcases[slug], fromDom, comparable);

        /// <summary>Builds a document with <paramref name="build"/> and returns what <see cref="BuildAsync(string, bool, bool)"/> does for a showcase.</summary>
        /// <param name="build">builds the document with the generator</param>
        /// <param name="fromDom">whether the pages are made from the DOM the builders keep beside their boxes</param>
        /// <param name="comparable">whether the style dumps leave out what the two descriptions legitimately say differently (see <see cref="DeclarativeBoxDump.Style"/>)</param>
        public static async Task<(List<(string Style, string Geometry)> Pages, List<string> Content)> BuildAsync(Func<PdfGenerator, Task<PeachPdfDocument>> build, bool? fromDom, bool comparable = false)
        {
            var pages = new List<(string Style, string Geometry)>();
            var style = "";
            var generator = new PdfGenerator();
            var savedObserver = PdfGenerator.DeclarativePageObserver.Value;
            var savedFromDom = HtmlDocument.DeclarativeFromDom.Value;
            HtmlDocument.DeclarativeFromDom.Value = fromDom;
            PdfGenerator.DeclarativePageObserver.Value = (document, laidOut) =>
            {
                var root = document.Container.Root!;

                // What the page is made of, before layout writes the sizes it resolved into the styles; then where layout put each box.
                if (laidOut)
                    pages.Add((style, DeclarativeBoxDump.Geometry(root)));
                else
                    style = DeclarativeBoxDump.Style(root, comparable: comparable);
            };

            var content = new List<string>();
            try
            {
                var document = await build(generator);
                var file = document.Inspect();
                foreach (var page in file.Pages)
                    content.Add(file.ContentText(page));

                // The structure tree of a tagged document: each element's type and what it holds (marked content, other elements), indented by depth.
                var structure = new System.Text.StringBuilder();
                foreach (var element in file.StructureRoot)
                    AppendStructure(element, 0, structure);
                content.Add("structure tree\n" + structure);
            }
            finally
            {
                PdfGenerator.DeclarativePageObserver.Value = savedObserver;
                HtmlDocument.DeclarativeFromDom.Value = savedFromDom;
            }

            return (pages, content);
        }

        private static void AppendStructure(StructElem element, int depth, System.Text.StringBuilder text)
        {
            text.Append(' ', depth).Append(element.StructureType).Append(" kids=").Append(element.AllKids.Count).Append('\n');
            foreach (var kid in element.Kids)
                AppendStructure(kid, depth + 1, text);
        }
    }
}
