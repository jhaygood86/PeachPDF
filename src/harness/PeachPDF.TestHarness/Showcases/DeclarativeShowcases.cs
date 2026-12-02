using PeachDrawing.Core;
using PeachPDF;
using PeachPDF.Layout;
using ScottPlot;
using PdfPageLabelStyle = PeachDrawing.PDF.PdfPageLabelStyle;

/// <summary>The declarative-API showcases, built by the harness and by the box-dump tests: one place, so what a test pins is what the site shows.</summary>
internal static class DeclarativeShowcases
{
    // A letterhead file built with PeachDrawing.PDF itself, so the showcase needs no fixture on disk: a band across the top and a frame
    // around the page. OverlayFile/UnderlayFile read pages of an existing PDF - this is the stand-in for the file a caller would have.
    static byte[] BuildLetterheadFile()
    {
        const double a4Width = 595.28, a4Height = 841.89;
        using var composer = new PeachDrawing.PDF.PdfComposer(new PeachDrawing.PDF.PdfRenderContext());
        var canvas = composer.AddPage(a4Width, a4Height).Canvas;
        var band = canvas.GetSolidBrush(PaintColor.FromArgb(255, 200, 70, 30));
        canvas.DrawRectangle(band, 0, 0, a4Width, 36);
        var frame = canvas.GetPen(canvas.GetSolidBrush(PaintColor.FromArgb(255, 200, 70, 30)));
        frame.Width = 1.5;
        canvas.DrawRectangle(frame, 14, 50, a4Width - 28, a4Height - 64);
        using var stream = new MemoryStream();
        composer.Save(stream);
        return stream.ToArray();
    }

    public static async Task<PeachPdfDocument> FileLayers(PdfGenerator gen)
    {
        var letterhead = BuildLetterheadFile();
        return await gen.CreateDocument(doc =>
        {
            doc.UnderlayFile(layer => layer.File(letterhead).SourcePages("1").RepeatSourcePages("1"));

            for (var i = 1; i <= 3; i++)
            {
                var number = i;
                doc.Page(page =>
                {
                    page.Size(PageSize.A4);
                    page.Margin(60);
                    page.Content(container => container.Text($"Page {number} of the report, on letterhead."));
                });
            }
        });
    }

    public static async Task<PeachPdfDocument> MergedReports(PdfGenerator gen)
    {
        static Action<IDocumentBuilder> Report(string title, int lines) => doc => doc.Page(page =>
        {
            page.Size(300, 300);
            page.Margin(24);
            page.Header(header => header.Text(t => t.Span(title).Bold()));
            page.Footer(footer => footer.Text(t =>
            {
                t.Span("Page ");
                t.CurrentPageNumber();
                t.Span(" of ");
                t.TotalPages();
            }));
            page.Content(container => container.Column(column =>
            {
                for (var i = 1; i <= lines; i++)
                    column.Item().Height(30).Text($"{title}, line {i}");
            }));
        });

        return await gen.CreateMergedDocument(DocumentMerge.Of(Report("Q1", 14), Report("Q2", 22)).UseContinuousPageNumbers());
    }

    public static async Task<PeachPdfDocument> Barcodes(PdfGenerator gen) => await gen.CreateDocument(doc => doc.Page(page =>
    {
        page.Size(400, 480);
        page.Margin(24);
        page.Content(container => container.Column(column =>
        {
            column.Spacing(14);
            column.Item().Row(row =>
            {
                row.Spacing(24);
                row.Item().Width(120).QrCode("https://peachpdf.net/", s => s.ModuleSize = PdfLength.Points(2.5));
                row.Item().Width(120).DataMatrix("PeachPDF 0.10", s => s.ModuleSize = PdfLength.Points(4));
            });
            column.Item().Code128("PeachPDF-2026", s => s.ModuleSize = PdfLength.Points(1.1));
            column.Item().Gs1128("(01)09501101530003(10)AB-123", s => s.ModuleSize = PdfLength.Points(1));
            column.Item().Row(row =>
            {
                row.Spacing(18);
                row.Item().Width(125).Ean13("590123412345");
                row.Item().Width(100).Ean8("9638507");
                row.Item().Width(125).UpcA("03600029145");
            });
        }));
    }));

    public static async Task<PeachPdfDocument> PageLabels(PdfGenerator gen) => await gen.CreateDocument(doc =>
    {
        doc.Page(page =>
        {
            page.Size(300, 160).Margin(20);
            page.PageLabel(PdfPageLabelStyle.RomanLower);
            page.Content(c => c.Text("Front matter: the viewer labels this page i."));
        });
        doc.Page(page =>
        {
            page.Size(300, 160).Margin(20);
            page.PageLabel(PdfPageLabelStyle.Decimal);
            page.Content(c => c.Text("Body: the viewer labels this page 1 and the next 2."));
        });
        doc.Page(page =>
        {
            page.Size(300, 160).Margin(20);
            page.Content(c => c.Text("Still the body: label 2."));
        });
        doc.Page(page =>
        {
            page.Size(300, 160).Margin(20);
            page.PageLabel(PdfPageLabelStyle.Decimal, prefix: "A-");
            page.Content(c => c.Text("Appendix: the viewer labels this page A-1."));
        });
    });

    public static async Task<PeachPdfDocument> DocumentAppendPdf(PdfGenerator gen)
    {
        var regulations = await gen.CreateDocument(doc =>
        {
            for (var i = 1; i <= 2; i++)
            {
                var number = i;
                doc.Page(page =>
                {
                    page.Size(300, 300);
                    page.Margin(24);
                    page.Content(container => container.Background(PdfColor.FromHex("#F4EFE6")).Padding(16).Column(column =>
                    {
                        column.Spacing(8);
                        column.Item().Text(t => t.Span($"Regulations, sheet {number}").Bold());
                        column.Item().Text("A file the project ships, written once and dropped into every permit.");
                    }));
                });
            }
        });
        using var regulationsStream = new MemoryStream();
        regulations.Save(regulationsStream);
        var regulationsFile = regulationsStream.ToArray();

        return await gen.CreateDocument(doc =>
        {
            doc.Prepend(regulationsFile, PeachDrawing.PDF.PdfCopyMode.ObjectCopy);
            doc.Page(page =>
            {
                page.Size(300, 300);
                page.Margin(24);
                page.Footer(footer => footer.Text(t =>
                {
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                }));
                page.Content(container => container.Column(column => column.Item().Text("The permit, generated on demand.")));
            });
            doc.Append(PeachDrawing.PDF.PdfOperation.LoadBytes(regulationsFile).TakePages("1"));
            doc.UseContinuousPageNumbers();
        });
    }

    public static async Task<PeachPdfDocument> DeclarativeApi(PdfGenerator gen)
    {
        return await gen.CreateDocument(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSize.A4);
                page.Margin(24);
                page.Header(header => header.Text(t =>
                {
                    t.Alignment(TextAlignment.Center);
                    t.Span("Quarterly Report").Bold().FontColor(PdfColor.FromRgb(70, 70, 70));
                }));
                page.Footer(footer => footer.Text(t =>
                {
                    t.Alignment(TextAlignment.Center);
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                }));
                page.Content(container =>
                {
                    container.Column(column =>
                    {
                        column.Spacing(16);

                        column.Item()
                            .Padding(16).Border(1, PdfColor.FromHex("#DDDDDD")).CornerRadius(8)
                            .Background(PdfColor.FromRgb(248, 248, 248))
                            .Shadow(new PdfBoxShadow(PdfColor.FromArgb(40, 0, 0, 0), 0, 3, 6))
                            .Text(t =>
                            {
                                t.Span("Built directly in C# - ").FontSize(14);
                                t.Span("no HTML or CSS strings involved.").FontSize(14).Italic();
                            });

                        column.Item().Table(table =>
                        {
                            table.Columns(columns =>
                            {
                                columns.RelativeColumn(2);
                                columns.RelativeColumn(1);
                                columns.RelativeColumn(1);
                            });
                            table.Header(header =>
                            {
                                header.Cell().Padding(4).Text(t => t.Span("Region").Bold());
                                header.Cell().Padding(4).Text(t => t.Span("Q1").Bold());
                                header.Cell().Padding(4).Text(t => t.Span("Q2").Bold());
                            });
                            foreach (var (region, q1, q2) in new[] { ("North", "$42k", "$48k"), ("South", "$31k", "$35k"), ("West", "$27k", "$30k") })
                            {
                                table.Row(row =>
                                {
                                    row.Cell().Padding(4).Text(region);
                                    row.Cell().Padding(4).Text(q1);
                                    row.Cell().Padding(4).Text(q2);
                                });
                            }
                        });

                        column.Item().LineHorizontal(1, PdfColor.FromHex("#BBBBBB"), dashed: true);

                        column.Item().UnorderedList(list =>
                        {
                            list.Item().Text("Revenue grew across every region.");
                            list.Item().Text("West opened its first retail location.");
                        }, PdfListMarkerType.Disc);

                        column.Item().ClampLines(2, "… [continued]").Text(
                            "A full year in review: every region grew its revenue year over year, led by a " +
                            "particularly strong second half, and the West region opened its first physical " +
                            "retail location - a milestone the team has been working toward since the start " +
                            "of the fiscal year.");

                        column.Item().Text(t =>
                        {
                            t.Span("Auto-detected direction, per span: ").Direction(PdfTextDirection.Auto);
                            t.Span("this paragraph resolves left-to-right.").Direction(PdfTextDirection.Auto);
                        });

                        column.Item().Row(row =>
                        {
                            row.Spacing(12);

                            row.Item().Grow().Svg(
                                """
                                <svg xmlns="http://www.w3.org/2000/svg" width="300" height="180" viewBox="0 0 100 60">
                                  <circle cx="50" cy="30" r="26" fill="#FFDEE9" stroke="#B5FFFC" stroke-width="3"/>
                                  <text x="50" y="34" font-size="10" text-anchor="middle" fill="#444">Hand-authored</text>
                                </svg>
                                """);

                            var scatterPlot = new Plot();
                            scatterPlot.Add.Scatter(
                                new double[] { 1, 2, 3, 4, 5, 6 },
                                new double[] { 12, 18, 15, 24, 21, 30 });
                            scatterPlot.Title("Weekly signups");
                            row.Item().Grow().Svg(scatterPlot.GetSvgXml(300, 180));
                        });

                        column.Item().Width(300).Height(160).Image(size =>
                        {
                            var barPlot = new Plot();
                            barPlot.Add.Bars([42, 31, 27]);
                            barPlot.Title("Q1 revenue by region ($k)");
                            return barPlot.GetImageBytes((int)size.Width * 2, (int)size.Height * 2, ImageFormat.Png);
                        });
                    });
                });
            });
        });
    }

    public static async Task<PeachPdfDocument> SectionedPageNumbers(PdfGenerator gen)
    {
        return await gen.CreateDocument(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSize.A4);
                page.Margin(36);
                page.Footer(footer => footer.Text(t =>
                {
                    t.Alignment(TextAlignment.Center);
                    t.Span("Doc ");
                    t.CurrentPageNumber();
                    t.Span("/");
                    t.TotalPages();
                    t.Span("  ·  Chapter ");
                    t.PageNumberWithinSection("chapter1");
                    t.Span("/");
                    t.TotalPagesWithinSection("chapter1");
                }));
                page.Content(content => content.Column(column =>
                {
                    column.Spacing(12);
                    column.Item().Text(t => t.Span("Front matter (outside the section)").Bold().FontSize(16));
                    for (var i = 0; i < 10; i++)
                    {
                        column.Item().Height(28).Text($"Front matter, line {i + 1}. Not counted by the chapter's own page numbers.");
                    }

                    column.Item().BeginPageNumberOfSection("chapter1").Text(t => t.Span("Chapter 1").Bold().FontSize(16));
                    for (var i = 0; i < 24; i++)
                    {
                        var paragraph = column.Item().Height(28);
                        if (i == 23) paragraph = paragraph.EndPageNumberOfSection("chapter1");
                        paragraph.Text($"Chapter 1, paragraph {i + 1}.");
                    }

                    column.Item().Text(t => t.Span("Appendix (outside the section)").Bold().FontSize(16));
                    for (var i = 0; i < 10; i++)
                    {
                        column.Item().Height(28).Text($"Appendix, line {i + 1}. Also not counted by the chapter's own page numbers.");
                    }
                }));
            });
        });
    }

    public static Task<PeachPdfDocument> StylesheetAndHtml(PdfGenerator gen) => StylesheetAndHtml(gen, ".invoice-title { color: #2C3E50; }");

    /// <summary>The stylesheet showcase with its own rule for the title replaced, for a test that changes what the rule declares.</summary>
    public static async Task<PeachPdfDocument> StylesheetAndHtml(PdfGenerator gen, string invoiceTitleRule)
    {
        var stylesheet = await gen.ParseStyleSheet(
            $$"""
            {{invoiceTitleRule}}
            .line-item.highlight { background-color: #FFF3CD; }
            @page { margin: 28pt; }
            """);

        return await gen.CreateDocument(doc =>
        {
            doc.Stylesheet(stylesheet);
            doc.Page(page =>
            {
                page.Size(PageSize.A4);
                page.Header(header => header.Text(t => t.Span("Invoice #1042").Bold()));
                page.Content(container =>
                {
                    container.Column(column =>
                    {
                        column.Spacing(14);

                        column.Item().Class("invoice-title").Text(t => t.Span("Acme Consulting Services").FontSize(16).Bold());

                        column.Item().Table(table =>
                        {
                            table.Columns(columns =>
                            {
                                columns.RelativeColumn(3);
                                columns.RelativeColumn(1);
                            });
                            table.Header(header =>
                            {
                                header.Cell().Text(t => t.Span("Item").Bold());
                                header.Cell().Text(t => t.Span("Amount").Bold());
                            });
                            table.Row(row =>
                            {
                                row.Cell().Class("line-item").Text("Consulting hours");
                                row.Cell().Class("line-item").Text("$4,200");
                            });
                            table.Row(row =>
                            {
                                row.Cell().Class("line-item highlight").Text("Rush delivery fee");
                                row.Cell().Class("line-item highlight").Text("$350");
                            });
                        });

                        column.Item().Html(
                            """
                            <p>These terms apply to <strong><slot name="customer">this customer</slot></strong>
                            until the invoice is settled in full.</p>
                            """,
                            onSlot: (slot, slotContainer) =>
                            {
                                if (slot.Name == "customer")
                                {
                                    slotContainer.Text("Example Retail Co.");
                                }
                            });
                    });
                });
            });
        });
    }

    public static async Task<PeachPdfDocument> TransformsAndFlow(PdfGenerator gen)
    {
        return await gen.CreateDocument(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSize.A4);
                page.Margin(36);
                page.Content(content => content.Column(column =>
                {
                    column.Spacing(24);

                    column.Item().Row(row =>
                    {
                        row.Spacing(40);
                        row.Item().Width(110).Height(60).Background(PdfColor.FromHex("#4C8BF5")).Text("Plain");
                        row.Item().Width(110).Height(60).Background(PdfColor.FromHex("#4C8BF5")).Rotate(15).Text("Rotate(15)");
                        row.Item().Width(110).Height(60).Background(PdfColor.FromHex("#4C8BF5")).FlipHorizontal().Text("FlipHorizontal");
                        row.Item().Width(110).Height(60).Background(PdfColor.FromHex("#4C8BF5")).Opacity(0.4).Text("Opacity(0.4)");
                    });

                    column.Item().Width(PdfLength.Percent(100)).MaxWidth(300).Background(PdfColor.FromHex("#E6EEFC")).Padding(8).Text("MaxWidth(300) caps a 100% width");
                    column.Item().Height(70).Row(row =>
                    {
                        row.Item().Width(200).Height(60).Background(PdfColor.FromHex("#F4B183")).ZIndex(2).Text("ZIndex(2)");
                        row.Item().Width(200).Height(60).TranslateX(-60).TranslateY(20).Background(PdfColor.FromHex("#A9D18E")).Text("TranslateX(-60)");
                    });

                    column.Item().MultiColumn(m =>
                    {
                        m.Columns(3).Spacing(18).BalanceHeight();
                        m.Content().Column(c =>
                        {
                            c.Spacing(6);
                            for (var i = 1; i <= 9; i++)
                            {
                                c.Item().Text($"Column item {i}");
                            }
                        });
                    });
                }));
            });
        });
    }

}
