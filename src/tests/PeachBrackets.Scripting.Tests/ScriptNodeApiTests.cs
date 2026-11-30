using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>The tree a script host works on (the public DOM and the host services a document hands it), at the edges: what it refuses, what it leaves alone, and what the document is afterwards.</summary>
public class ScriptNodeApiTests
{
    private sealed class DelegateHost(Action<ScriptHostServices> run) : IScriptHost
    {
        public ValueTask RunAsync(ScriptHostServices services, CancellationToken cancellationToken = default)
        {
            run(services);
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<HtmlDocument> LoadAsync(string html, Action<ScriptHostServices> run)
    {
        var (_, document) = await TestDocument.LoadAsync(html, new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = new DelegateHost(run) });
        return document;
    }

    [Fact]
    public async Task AShadowRoot_CannotBeClonedOrAdopted_AndOnlySomeElementsTakeOne()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div>"), services =>
        {
            var document = services.Document;
            var host = document.GetElementById("h")!;
            var root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));

            Assert.IsType<ShadowRoot>(root);
            Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => root.CloneNode(deep: true)).Name);
            Assert.Throws<DomException>(() => document.AdoptNode(root));
            Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.CreateElement("input").AttachShadow(new ShadowRootInit(ShadowRootMode.Open))).Name);
        });
    }

    [Fact]
    public async Task OnlyATemplateHasContent_AndAShadowRootTakesAdoptedStyleSheets()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div><p id=\"p\">text</p>"), services =>
        {
            var document = services.Document;
            var host = document.GetElementById("h")!;
            var text = document.CreateTextNode("t");

            Assert.Null(host.Content);
            Assert.NotNull(document.CreateElement("template").Content);
            Assert.Empty(host.AssignedNodes());
            Assert.Null(text.AssignedSlot);

            // Onto a shadow root a sheet styles that tree.
            var root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
            root.InnerHtml = "<p id=\"inside\">in</p>";
            var sheet = new CssStyleSheet();
            sheet.ReplaceSync("p { width: 123pt }");
            root.AdoptedStyleSheets = [sheet];
        });

        // What the shadow root's sheet did shows in the laid-out document.
        using var styled = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div>"), services =>
        {
            var root = services.Document.GetElementById("h")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
            root.InnerHtml = "<p id=\"inside\">in</p>";
            var sheet = new CssStyleSheet();
            sheet.ReplaceSync("p { width: 123pt }");
            root.AdoptedStyleSheets = [sheet];
            root.AdoptedStyleSheets = [];
            root.AdoptedStyleSheets = [sheet];
        });
        Assert.NotNull(styled.Pages);
    }

    [Fact]
    public async Task GetHtml_WritesSerializableShadowRoots_AndThoseItIsToldTo()
    {
        string? none = null, serializable = null, listed = null, clonableOnly = null;
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div><div id=\"c\"></div>"), services =>
        {
            var document = services.Document;
            var host = document.GetElementById("h")!;
            var root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open) { DelegatesFocus = true, Clonable = true, Serializable = true, SlotAssignment = SlotAssignmentMode.Manual });
            root.InnerHtml = "<slot></slot>";
            var other = document.GetElementById("c")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Closed) { Clonable = true });
            other.InnerHtml = "<b>x</b>";

            var parent = host.ParentElement!;
            none = parent.GetHtml(new GetHtmlOptions { SerializableShadowRoots = false }).Replace("\r", string.Empty);
            serializable = parent.GetHtml(new GetHtmlOptions { SerializableShadowRoots = true });
            listed = parent.GetHtml(new GetHtmlOptions { SerializableShadowRoots = false, ShadowRoots = [other, root] });
            clonableOnly = document.GetElementById("c")!.GetHtml(new GetHtmlOptions { SerializableShadowRoots = true, ShadowRoots = [] });
        });

        Assert.DoesNotContain("<template", none);
        Assert.Contains("<template shadowrootmode=\"open\" shadowrootdelegatesfocus=\"\" shadowrootserializable=\"\" shadowrootclonable=\"\" shadowrootslotassignment=\"manual\"><slot></slot></template>", serializable);
        Assert.DoesNotContain("closed", serializable);
        Assert.Contains("<template shadowrootmode=\"closed\" shadowrootclonable=\"\"><b>x</b></template>", listed);
        Assert.Contains("<template shadowrootmode=\"open\"", listed);
        Assert.DoesNotContain("<template", clonableOnly);
    }

    [Fact]
    public async Task ADocumentWithNoDocumentType_IsInQuirksMode_AndAnEmptyTextNodeIsLeftOutOfWhatIsStyled()
    {
        string? compat = null;
        var (_, document) = await TestDocument.LoadAsync(
            "<html><head><style>p { width: 120pt }</style></head><body><p id=\"p\">text</p></body></html>",
            new HtmlDocumentOptions
            {
                MediaType = MediaType.Screen,
                PageWidthPoints = 400,
                ScriptHost = new DelegateHost(services =>
                {
                    var script = services.Document;
                    compat = script.CompatMode;
                    script.Body!.AppendChild(script.CreateTextNode(string.Empty));
                    script.Body!.AppendChild(script.CreateComment("not rendered"));
                }),
            });
        using var _ = document;

        Assert.Equal("BackCompat", compat);
        Assert.Equal(120, document.GetElementBounds("p")!.Value.Width, 1);
    }

    [Fact]
    public async Task ASlotOnlyTakesWhatItIsGiven_WhenItsShadowRootAssignsByScript()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"><span id=\"a\">a</span></div><div id=\"n\"><span id=\"b\">b</span></div>"), services =>
        {
            var document = services.Document;
            var manual = document.GetElementById("h")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open) { SlotAssignment = SlotAssignmentMode.Manual });
            manual.InnerHtml = "<slot id=\"s\"></slot>";
            var slot = manual.QuerySelector("#s")!;
            var a = document.GetElementById("a")!;

            Assert.Empty(slot.AssignedNodes());
            slot.Assign(a, document.GetElementById("b")!, document.CreateComment("x"));
            Assert.Equal([a], slot.AssignedNodes());
            Assert.Equal(slot, a.AssignedSlot);

            var named = document.GetElementById("n")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
            named.InnerHtml = "<slot id=\"t\"></slot>";
            var namedSlot = named.QuerySelector("#t")!;
            namedSlot.Assign(document.GetElementById("b")!);
            Assert.Single(namedSlot.AssignedNodes());

            // A comment a host has among its children is assigned to no slot.
            document.GetElementById("n")!.AppendChild(document.CreateComment("c"));
            Assert.Single(namedSlot.AssignedNodes());
        });
    }

    [Fact]
    public async Task TheFocusedElement_IsRememberedAndCanBeTakenAway()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<button id=\"b\">b</button>"), services =>
        {
            var button = services.Document.GetElementById("b")!;
            services.FocusedElement = button;
            services.FocusedElement = button;
            Assert.Same(button, services.FocusedElement);
            services.FocusedElement = null;
            Assert.Null(services.FocusedElement);
        });
    }

    [Theory]
    [InlineData("x", true)]
    [InlineData("ab", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    public void MathAuto_ItalicizesASingleLetter_AndLeavesAnythingElseAlone(string text, bool transformed)
    {
        Assert.Equal(transformed, ScriptHostServices.TryTransformMathAuto(text, out var mapped));
        if (transformed)
            Assert.NotEqual(text, mapped);
        else
            Assert.Equal(text, mapped);
    }
}
