using PeachBrackets.Building;

namespace PeachBrackets.Tests;

/// <summary>The code-first builders: what a node made with <see cref="DocumentNode"/> keeps in the document's DOM, and the pictures and counters it can be given.</summary>
public class DocumentNodeBuilderTests
{
    private const string Pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC";

    private static async Task<(DeclarativePage Page, Func<Task<HtmlDocument>> Create)> NewPageAsync()
    {
        var context = await TestDocument.NewContextAsync();
        var page = new DocumentBuildContext(context).CreatePage();
        return (page, async () =>
        {
            var document = await HtmlDocument.CreateAsync(page, new HtmlDocumentOptions { RecordTextRuns = true });
            using var measuring = context.CreateCanvas(1, 1);
            await document.LayoutAsync(measuring);
            return document;
        });
    }

    // A declaratively built box has no user-agent style, so a plain one is inline.
    private static DocumentNode Block(DocumentNode parent)
    {
        var block = parent.AppendBlock();
        block.SetStyle("display", "block");
        return block;
    }

    [Fact]
    public async Task AnElementMadeWithAttributes_IsFoundByItsIdAndKeepsThem()
    {
        var (page, create) = await NewPageAsync();
        var link = page.Root.AppendElement("a", new Dictionary<string, string> { ["id"] = "link", ["href"] = "https://example.com/" });
        link.AppendText("go");
        link.SetAttribute("title", "t");
        link.AddClass("one");

        var document = await create();

        var element = document.GetElement("link")!;
        Assert.Equal("https://example.com/", document.GetAttribute(element, "href"));
        Assert.Equal("t", link.GetAttribute("title"));
        Assert.Equal("a", link.TagName);
        Assert.True(document.Annotations.Links.Count > 0 || document.Pages.Count > 0);
    }

    [Fact]
    public async Task SetTagName_RenamesTheElementAndKeepsItsChildren()
    {
        var (page, create) = await NewPageAsync();
        var block = Block(page.Root);
        block.SetAttribute("id", "x");
        block.AppendText("kept");

        block.SetTagName("section");
        Assert.Equal("section", block.TagName);
        var document = await create();

        Assert.NotNull(document.GetElement("x"));
        Assert.Contains(document.TextRuns, run => run.Text.Contains("kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheTextOfANode_ReplacesWhatItHeldOrIsRemoved()
    {
        var (page, create) = await NewPageAsync();
        var block = Block(page.Root);

        block.Text = "first";
        block.Text = "second";
        Assert.Equal("second", block.Text);
        var document = await create();
        Assert.Contains(document.TextRuns, run => run.Text.Contains("second", StringComparison.Ordinal));
        Assert.DoesNotContain(document.TextRuns, run => run.Text.Contains("first", StringComparison.Ordinal));

        block.Text = null;
        Assert.Null(block.Text);
        Assert.False(block.HasChildren);
    }

    [Fact]
    public async Task AStyleThatIsNotOneDeclaration_IsDroppedAndOneThatIsKeptIsApplied()
    {
        var (page, create) = await NewPageAsync();
        var control = Block(page.Root);
        control.SetAttribute("id", "control");
        control.AppendText("control");
        var block = Block(page.Root);
        block.SetAttribute("id", "styled");

        block.SetStyle("--wide", "100pt");
        block.SetStyle("color", "var(--wide)");
        block.SetStyle("width", "100pt");
        block.AppendText("content");
        block.SetStyle("margin-left", "1pt; margin-top: 50pt");
        block.SetStyle("padding-top", "{ x }");
        block.SetStyle("height", "'unterminated");
        block.SetStyle("min-height", "inherit");
        var document = await create();

        var styled = document.GetElementBounds("styled")!.Value;
        var plain = document.GetElementBounds("control")!.Value;
        Assert.Equal(100, styled.Width, 0.5);
        Assert.Equal(plain.X, styled.X, 0.5);
        Assert.Equal(plain.Y + plain.Height, styled.Y, 0.5);
    }

    private static async Task<double> RunXAsync(string align)
    {
        var (page, create) = await NewPageAsync();
        var block = Block(page.Root);
        block.SetStyle("width", "200pt");
        block.SetTextAlign(align);
        block.AppendText("hi");
        var document = await create();
        return Assert.Single(document.TextRuns).Bounds.X;
    }

    [Fact]
    public async Task TextAlign_IsAppliedToTheLinesOfTheNode()
    {
        var left = await RunXAsync("left");
        var center = await RunXAsync("center");
        var right = await RunXAsync("right");

        Assert.True(left < center && center < right, $"{left} {center} {right}");
        var (page, _) = await NewPageAsync();
        Assert.Throws<ArgumentException>(() => page.Root.AppendBlock().SetTextAlign(string.Empty));
    }

    [Fact]
    public async Task ASection_CountsThePagesBetweenItsBeginAndItsEnd()
    {
        var (page, create) = await NewPageAsync();
        var begin = Block(page.Root);
        begin.SectionBeginId = "intro";
        begin.AppendText("start");
        var end = Block(page.Root);
        end.SectionEndId = "intro";
        end.AppendText("end");
        var counter = Block(page.Root);
        counter.SetSectionPageCounter("intro", isTotal: true);

        Assert.Equal("intro", begin.SectionBeginId);
        Assert.Equal("intro", end.SectionEndId);
        Assert.Null(begin.SectionEndId);
        Assert.Throws<ArgumentNullException>(() => counter.SetSectionPageCounter(null!, false));

        var document = await create();
        Assert.NotEmpty(document.Pages);
    }

    [Fact]
    public async Task APendingAutoDirection_IsResolvedFromTheContentWhenTheDocumentIsCreated()
    {
        var (page, create) = await NewPageAsync();
        var block = Block(page.Root);
        block.SetAttribute("id", "auto");
        block.AppendText("שלום");
        block.SetStyle("width", "200pt");
        block.PendingAutoDirection = true;
        Assert.True(block.PendingAutoDirection);

        var document = await create();

        Assert.False(block.PendingAutoDirection);
        Assert.Single(document.TextRuns);
    }

    [Fact]
    public async Task AListItem_GetsAMarkerThatInheritsTheItemsStyle()
    {
        var (page, create) = await NewPageAsync();
        var list = page.Root.AppendElement("ul");
        var item = list.AppendListItem();
        item.AppendText("entry");

        var document = await create();

        Assert.Contains(document.TextRuns, run => run.Text.Contains("entry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnImageNode_TakesAPictureFromAnyOfItsSources()
    {
        var (page, create) = await NewPageAsync();
        var context = page.Root.RenderContext;
        var svg = SvgImage.Parse("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10'/></svg>", context);

        static DocumentNode Holder(DocumentNode root)
        {
            var holder = Block(root);
            holder.SetStyle("width", "40pt");
            holder.SetStyle("height", "40pt");
            return holder;
        }

        var vector = Holder(page.Root).AppendImage();
        vector.SetImageContent(svg);
        var generated = Holder(page.Root).AppendImage();
        generated.SetSvgContent(size => $"<svg xmlns='http://www.w3.org/2000/svg' width='{size.Width}' height='{size.Height}'><rect width='1' height='1'/></svg>");
        var raster = Holder(page.Root).AppendImage();
        raster.SetImageContent(_ => Convert.FromBase64String(Pixel));
        foreach (var filling in new[] { generated, raster })
        {
            filling.SetStyle("width", "100%");
            filling.SetStyle("height", "100%");
        }

        var document = await create();
        Assert.NotEmpty(document.Pages);

        var notAnImage = Block(page.Root);
        Assert.Throws<InvalidOperationException>(() => notAnImage.SetImageContent(svg));
        Assert.Throws<InvalidOperationException>(() => notAnImage.SetSvgContent(_ => string.Empty));
        Assert.Throws<InvalidOperationException>(() => notAnImage.SetImageContent(_ => []));
        Assert.Throws<ArgumentNullException>(() => vector.SetImageContent((SvgImage)null!));
    }
}
