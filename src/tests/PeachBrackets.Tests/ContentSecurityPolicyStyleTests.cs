using System.Security.Cryptography;
using System.Text;

namespace PeachBrackets.Tests;

/// <summary>
/// A document's Content Security Policy (<c>meta http-equiv</c>) decides whether its inline styles apply: <c>style-src-elem</c> for <c>style</c> elements and
/// <c>style-src-attr</c> for <c>style</c> attributes, each falling back to <c>style-src</c> and then <c>default-src</c>. Read through what the document lays out.
/// </summary>
public class ContentSecurityPolicyStyleTests
{
    private const string Css = "#box{width:100pt}";
    private const string InlineStyle = "width:100pt";

    private static string Hash(string algorithm, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        return algorithm switch
        {
            "sha256" => $"'sha256-{Convert.ToBase64String(SHA256.HashData(data))}'",
            "sha384" => $"'sha384-{Convert.ToBase64String(SHA384.HashData(data))}'",
            _ => $"'sha512-{Convert.ToBase64String(SHA512.HashData(data))}'",
        };
    }

    private static string Meta(string policy) => $"<meta http-equiv=\"Content-Security-Policy\" content=\"{policy}\">";

    private static async Task<double> WidthAsync(string body, string head)
    {
        var (_, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap(body, head), new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400 });
        using (document)
            return document.GetElementBounds("box")!.Value.Width;
    }

    private static async Task<bool> StyleElementAppliesAsync(params string[] policies)
    {
        var head = string.Concat(policies.Select(Meta)) + $"<style nonce=\"abc\">{Css}</style>";
        return Math.Abs(await WidthAsync("<div id=\"box\"></div>", head) - 100) < 1;
    }

    private static async Task<bool> StyleAttributeAppliesAsync(params string[] policies) =>
        Math.Abs(await WidthAsync($"<div id=\"box\" style=\"{InlineStyle}\"></div>", string.Concat(policies.Select(Meta))) - 100) < 1;

    [Fact]
    public async Task WithNoPolicy_InlineStylesApply()
    {
        Assert.True(await StyleElementAppliesAsync());
        Assert.True(await StyleAttributeAppliesAsync());
    }

    [Theory]
    [InlineData("style-src-elem 'none'", false)]
    [InlineData("style-src 'none'", false)]
    [InlineData("default-src 'none'", false)]
    [InlineData("style-src-elem 'unsafe-inline'", true)]
    [InlineData("style-src-elem 'none'; style-src 'unsafe-inline'", false)]
    [InlineData("style-src-elem 'unsafe-inline'; style-src 'none'", true)]
    [InlineData("script-src 'none'", true)]
    [InlineData("style-src 'nonce-abc'", true)]
    [InlineData("style-src 'NONCE-abc'", true)]
    [InlineData("style-src 'nonce-other'", false)]
    [InlineData("style-src 'unsafe-inline' 'nonce-other'", false)]
    [InlineData("style-src 'unsafe-inline' 'nonce-abc'", true)]
    [InlineData("style-src 'sha256-mismatching='", false)]
    [InlineData("style-src 'unsafe-inline' 'sha256-mismatching='", false)]
    [InlineData("style-src 'self' https://example.com", false)]
    [InlineData("style-src 'md5-abcdefghijk='", false)]
    [InlineData("style-src 'sha256'", false)]
    [InlineData("style-src 'sha256xxxxxxxxxxxx'", false)]
    [InlineData("", true)]
    [InlineData(" ; ", true)]
    public async Task AStyleElement_IsAllowedByThePolicyDirectiveThatGovernsIt(string policy, bool allowed) =>
        Assert.Equal(allowed, await StyleElementAppliesAsync(policy));

    [Theory]
    [InlineData("sha256")]
    [InlineData("sha384")]
    [InlineData("sha512")]
    public async Task AStyleElement_MatchesByTheHashOfItsText(string algorithm)
    {
        Assert.True(await StyleElementAppliesAsync($"style-src {Hash(algorithm, Css)}"));
        Assert.False(await StyleElementAppliesAsync($"style-src {Hash(algorithm, "#box{width:50pt}")}"));
    }

    [Fact]
    public async Task SeveralPolicies_MustAllAllowTheStyle()
    {
        Assert.True(await StyleElementAppliesAsync("style-src 'unsafe-inline'", "default-src 'unsafe-inline'"));
        Assert.False(await StyleElementAppliesAsync("style-src 'unsafe-inline'", "style-src 'none'"));
    }

    [Fact]
    public async Task APolicyThatSaysNothingAboutStyles_LeavesThemAlone_EvenNextToOneThatDoes()
    {
        Assert.True(await StyleElementAppliesAsync("img-src 'none'", "style-src 'unsafe-inline'"));
    }

    [Theory]
    [InlineData("style-src-attr 'none'", false)]
    [InlineData("style-src 'none'", false)]
    [InlineData("default-src 'none'", false)]
    [InlineData("style-src-attr 'unsafe-inline'", true)]
    [InlineData("style-src-attr 'unsafe-inline'; style-src 'none'", true)]
    [InlineData("style-src-attr 'none'; style-src 'unsafe-inline'", false)]
    [InlineData("style-src-attr 'unsafe-inline' 'nonce-abc'", true)]
    [InlineData("style-src-attr 'nonce-abc'", false)]
    [InlineData("style-src-attr 'sha256-mismatching='", false)]
    [InlineData("style-src-attr 'unsafe-hashes' 'sha256-mismatching='", false)]
    public async Task AStyleAttribute_IsAllowedByThePolicyDirectiveThatGovernsIt(string policy, bool allowed) =>
        Assert.Equal(allowed, await StyleAttributeAppliesAsync(policy));

    [Fact]
    public async Task AStyleAttributeMatchesByHash_OnlyWithUnsafeHashes_WhereverItStandsInTheList()
    {
        var hash = Hash("sha256", InlineStyle);
        Assert.False(await StyleAttributeAppliesAsync($"style-src-attr {hash}"));
        Assert.True(await StyleAttributeAppliesAsync($"style-src-attr 'unsafe-hashes' {hash}"));
        Assert.True(await StyleAttributeAppliesAsync($"style-src-attr {hash} 'unsafe-hashes'"));
        Assert.True(await StyleAttributeAppliesAsync($"style-src-attr {Hash("sha384", InlineStyle)} 'unsafe-hashes'"));
        Assert.True(await StyleAttributeAppliesAsync($"style-src-attr {Hash("sha512", InlineStyle)} 'unsafe-hashes'"));
        Assert.False(await StyleAttributeAppliesAsync($"style-src-attr {Hash("sha256", "width:50pt")} 'unsafe-hashes'"));
    }

    [Fact]
    public async Task AMetaThatIsNotAPolicy_IsIgnored()
    {
        const string NotPolicies = "<meta http-equiv=\"refresh\" content=\"style-src 'none'\"><meta http-equiv=\"content-security-policy\">";
        var width = await WidthAsync($"<div id=\"box\" style=\"{InlineStyle}\"></div>", NotPolicies);

        Assert.Equal(100, width, 1);
    }
}
