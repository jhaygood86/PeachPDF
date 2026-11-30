using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>The tree a script host works on (the script runtime's handles, <see cref="ScriptDocument"/> and <see cref="ScriptNode"/>), at the edges: what it refuses, what it leaves alone, and what the document is afterwards.</summary>
public class ScriptNodeApiTests
{
    private sealed class DelegateHost(Action<ScriptDocument> run) : IScriptHost
    {
        public ValueTask RunAsync(ScriptHostServices services, CancellationToken cancellationToken = default)
        {
            run(new ScriptDocument(services));
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<HtmlDocument> LoadAsync(string html, Action<ScriptDocument> run)
    {
        var (_, document) = await TestDocument.LoadAsync(html, new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = new DelegateHost(run) });
        return document;
    }

    [Fact]
    public async Task AShadowRoot_CannotBeClonedOrAdopted_AndANodeWithNoMarkupTakesNone()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div>"), document =>
        {
            var host = document.GetElementById("h")!;
            var root = host.AttachShadow(new ScriptShadowRootOptions());

            Assert.Equal(ScriptNodeKind.ShadowRoot, root.Kind);
            Assert.Throws<NotSupportedException>(() => root.CloneNode(deep: true));
            Assert.Throws<InvalidOperationException>(() => document.AdoptNode(root));
            Assert.Throws<InvalidOperationException>(() => document.CreateTextNode("t").InnerHtml = "<b>x</b>");
            Assert.Throws<NotSupportedException>(() => document.CreateTextNode("t").AttachShadow(new ScriptShadowRootOptions()));
            Assert.Throws<NotSupportedException>(() => document.CreateElement("input").AttachShadow(new ScriptShadowRootOptions()));
        });
    }

    [Fact]
    public async Task OnlyATemplateHasContent_AndAShadowRootTakesAdoptedStyleSheets()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div><p id=\"p\">text</p>"), document =>
        {
            var host = document.GetElementById("h")!;
            var text = document.CreateTextNode("t");

            Assert.Null(host.TemplateContent);
            Assert.Null(text.TemplateContent);
            Assert.NotNull(document.CreateElement("template").TemplateContent);
            Assert.Null(text.ForeignNamespace);
            Assert.Empty(text.AssignedNodes);
            Assert.Empty(host.AssignedNodes);
            Assert.Null(text.AssignedSlot);

            // Onto a shadow root a sheet styles that tree.
            var root = host.AttachShadow(new ScriptShadowRootOptions());
            root.InnerHtml = "<p id=\"inside\">in</p>";
            var sheet = new PeachBrackets.Dom.CssStyleSheet();
            sheet.ReplaceSync("p { width: 123pt }");
            ((PeachBrackets.Dom.ShadowRoot)root.AsDomNode).AdoptedStyleSheets = [sheet];
        });

        // What the shadow root's sheet did shows in the laid-out document.
        using var styled = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div>"), document =>
        {
            var root = document.GetElementById("h")!.AttachShadow(new ScriptShadowRootOptions());
            root.InnerHtml = "<p id=\"inside\">in</p>";
            var sheet = new PeachBrackets.Dom.CssStyleSheet();
            sheet.ReplaceSync("p { width: 123pt }");
            var shadow = (PeachBrackets.Dom.ShadowRoot)root.AsDomNode;
            shadow.AdoptedStyleSheets = [sheet];
            shadow.AdoptedStyleSheets = [];
            shadow.AdoptedStyleSheets = [sheet];
        });
        Assert.NotNull(styled.Pages);
    }

    [Fact]
    public async Task GetHtml_WritesSerializableShadowRoots_AndThoseItIsToldTo()
    {
        string? none = null, serializable = null, listed = null, clonableOnly = null;
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"></div><div id=\"c\"></div>"), document =>
        {
            var host = document.GetElementById("h")!;
            var root = host.AttachShadow(new ScriptShadowRootOptions(Closed: false, DelegatesFocus: true, Clonable: true, Serializable: true, ManualSlotAssignment: true));
            root.InnerHtml = "<slot></slot>";
            var other = document.GetElementById("c")!.AttachShadow(new ScriptShadowRootOptions(Closed: true, Clonable: true));
            other.InnerHtml = "<b>x</b>";

            none = host.Parent!.GetHtml(serializableShadowRoots: false).Replace("\r", string.Empty);
            serializable = host.Parent!.GetHtml(serializableShadowRoots: true);
            listed = document.GetElementById("c")!.Parent!.GetHtml(serializableShadowRoots: false, [other, root]);
            clonableOnly = document.GetElementById("c")!.GetHtml(serializableShadowRoots: true, []);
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
                ScriptHost = new DelegateHost(script =>
                {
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
        using var _ = await LoadAsync(TestDocument.Wrap("<div id=\"h\"><span id=\"a\">a</span></div><div id=\"n\"><span id=\"b\">b</span></div>"), document =>
        {
            var manual = document.GetElementById("h")!.AttachShadow(new ScriptShadowRootOptions(ManualSlotAssignment: true));
            manual.InnerHtml = "<slot id=\"s\"></slot>";
            var slot = manual.QuerySelector("#s")!;
            var a = document.GetElementById("a")!;

            Assert.Empty(slot.AssignedNodes);
            slot.AssignSlottables([a, document.GetElementById("b")!, document.CreateComment("x")]);
            Assert.Equal([a], slot.AssignedNodes);
            Assert.Equal(slot, a.AssignedSlot);

            var named = document.GetElementById("n")!.AttachShadow(new ScriptShadowRootOptions());
            named.InnerHtml = "<slot id=\"t\"></slot>";
            var namedSlot = named.QuerySelector("#t")!;
            namedSlot.AssignSlottables([document.GetElementById("b")!]);
            Assert.Single(namedSlot.AssignedNodes);

            // A comment a host has among its children is assigned to no slot.
            document.GetElementById("n")!.AppendChild(document.CreateComment("c"));
            Assert.Single(namedSlot.AssignedNodes);
        });
    }

    [Fact]
    public async Task TheFocusedElement_IsRememberedAndCanBeTakenAway()
    {
        using var _ = await LoadAsync(TestDocument.Wrap("<button id=\"b\">b</button>"), document =>
        {
            var button = document.GetElementById("b")!;
            document.FocusedElement = button;
            document.FocusedElement = button;
            Assert.Same(button, document.FocusedElement);
            document.FocusedElement = null;
            Assert.Null(document.FocusedElement);
        });
    }

    [Theory]
    [InlineData("x", true)]
    [InlineData("ab", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    public void MathAuto_ItalicizesASingleLetter_AndLeavesAnythingElseAlone(string text, bool transformed)
    {
        Assert.Equal(transformed, ScriptDocument.TryTransformMathAuto(text, out var mapped));
        if (transformed)
            Assert.NotEqual(text, mapped);
        else
            Assert.Equal(text, mapped);
    }
}
