using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachPDF.Rendering;

namespace PeachBrackets.Engine.Tests.CSS;

/// <summary>
/// A document's Content Security Policy (<c>meta http-equiv</c>) decides whether its inline styles apply: <c>style-src-elem</c> for <c>style</c> elements,
/// <c>style-src-attr</c> for <c>style</c> attributes, each falling back to <c>style-src</c> and <c>default-src</c>.
/// </summary>
public class ContentSecurityPolicyStyleTests
{
    private const string GreenText = "color: rgb(0, 128, 0)";
    private const string GreenHash = "sha256-cgrWcJeXGgvsbzqeXr9ARPkciN38f5Rd6u0ahueqhkU=";

    [Theory]
    [InlineData("style-src-elem 'none'", false)]
    [InlineData("style-src 'none'", false)]
    [InlineData("default-src 'none'", false)]
    [InlineData("style-src-elem 'unsafe-inline'", true)]
    [InlineData("style-src-elem 'none'; style-src 'unsafe-inline'", false)]
    [InlineData("style-src-elem 'unsafe-inline'; style-src 'none'", true)]
    [InlineData("script-src 'none'", true)]
    [InlineData("style-src-elem 'sha256-mismatching='", false)]
    public void AStyleElementIsAllowedByThePolicyDirectiveThatGovernsIt(string policy, bool allowed)
    {
        var csp = new ContentSecurityPolicy();
        csp.Add(policy);
        Assert.Equal(allowed, csp.AllowsStyleElement("math { color: green }", null));
    }

    [Fact]
    public void AStyleElementMatchesByTheHashOfItsText()
    {
        const string text = "math { color: green }";
        var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        var csp = new ContentSecurityPolicy();
        csp.Add($"style-src 'sha256-{hash}'");
        Assert.True(csp.AllowsStyleElement(text, null));
        Assert.False(csp.AllowsStyleElement("math { color: red }", null));

        // An 'unsafe-inline' next to a hash no longer admits a style that does not match it.
        csp.Add("style-src 'unsafe-inline'");
        Assert.False(csp.AllowsStyleElement("math { color: red }", null));
    }

    [Theory]
    [InlineData("style-src-attr 'none'", false)]
    [InlineData("style-src 'none'", false)]
    [InlineData("style-src-attr 'unsafe-inline'", true)]
    [InlineData("style-src-attr 'unsafe-inline'; style-src 'none'", true)]
    [InlineData("style-src-attr 'none'; style-src 'unsafe-inline'", false)]
    [InlineData("style-src-attr 'sha256-mismatching='", false)]
    [InlineData("style-src-attr 'unsafe-hashes' 'sha256-mismatching='", false)]
    public void AStyleAttributeIsAllowedByThePolicyDirectiveThatGovernsIt(string policy, bool allowed)
    {
        var csp = new ContentSecurityPolicy();
        csp.Add(policy);
        Assert.Equal(allowed, csp.AllowsStyleAttribute(GreenText));
    }

    [Fact]
    public void AStyleAttributeHashOnlyCountsWithUnsafeHashes()
    {
        var withHashes = new ContentSecurityPolicy();
        withHashes.Add($"style-src-attr 'unsafe-hashes' '{GreenHash}'");
        Assert.True(withHashes.AllowsStyleAttribute(GreenText));

        var without = new ContentSecurityPolicy();
        without.Add($"style-src-attr '{GreenHash}'");
        Assert.False(without.AllowsStyleAttribute(GreenText));
    }

    [Fact]
    public void SeveralPoliciesMustAllAllowIt()
    {
        var csp = new ContentSecurityPolicy();
        csp.Add("style-src 'unsafe-inline'");
        csp.Add("style-src 'none'");
        Assert.False(csp.AllowsStyleAttribute(GreenText));
        Assert.True(new ContentSecurityPolicy().IsEmpty);
    }

    [Fact]
    public async Task ABlockedStyleElementDoesNotApplyAndAnAllowedOneDoes()
    {
        var blocked = await ParagraphColor("style-src-elem 'none'", "<style>p { color: rgb(0, 128, 0) }</style>", string.Empty);
        var allowed = await ParagraphColor("style-src-elem 'unsafe-inline'", "<style>p { color: rgb(0, 128, 0) }</style>", string.Empty);
        Assert.NotEqual("rgb(0, 128, 0)", blocked);
        Assert.Equal("rgb(0, 128, 0)", allowed);
    }

    [Fact]
    public async Task ABlockedStyleAttributeDoesNotApplyAndAnAllowedOneDoes()
    {
        var blocked = await ParagraphColor("style-src-attr 'none'", string.Empty, $" style=\"{GreenText}\"");
        var allowed = await ParagraphColor("style-src-attr 'unsafe-inline'", string.Empty, $" style=\"{GreenText}\"");
        Assert.NotEqual("rgb(0, 128, 0)", blocked);
        Assert.Equal("rgb(0, 128, 0)", allowed);
    }

    [Fact]
    public async Task AnAnchorWithoutAnHrefIsNotStyledAsALink()
    {
        var root = await BuildRoot("<!DOCTYPE html><html><body><a id=\"plain\">x</a><a id=\"link\" href=\"#t\">y</a></body></html>");
        var plain = DomUtils.GetBoxById(root, "plain");
        var link = DomUtils.GetBoxById(root, "link");
        Assert.NotEqual("rgb(0, 85, 187)", plain!.Color);
        Assert.Equal("rgb(0, 85, 187)", link!.Color);
    }

    private static async Task<string> ParagraphColor(string policy, string styleElement, string paragraphAttributes)
    {
        var html = $"<!DOCTYPE html><html><head><meta http-equiv=\"Content-Security-Policy\" content=\"{policy}\">{styleElement}</head><body><p{paragraphAttributes}>text</p></body></html>";
        var root = await BuildRoot(html);
        return DomUtils.GetBoxByTagName(root, "p")!.Color;
    }

    private static async Task<CssBox> BuildRoot(string html)
    {
        var renderContext = new HtmlRenderContext();
        var container = new HtmlContainerInt(renderContext);
        await container.SetHtml(html, null);

        var size = new Size(595, 842);
        container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
        container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

        using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
        await container.PerformLayout(graphics);

        Assert.NotNull(container.Root);
        return container.Root!;
    }
}
