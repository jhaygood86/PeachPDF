using PeachBrackets.Security;

namespace PeachBrackets.Tests;

/// <summary>The cross-origin isolation policies (COEP, COOP, CORP) read from headers and applied to what a document embeds, with no script host involved.</summary>
public class CrossOriginPolicyTests
{
    private static Dictionary<string, string[]> Headers(string name, string value) => new() { [name] = [value] };

    [Theory]
    [InlineData("require-corp", EmbedderPolicy.RequireCorp)]
    [InlineData("credentialless; report-to=\"x\"", EmbedderPolicy.Credentialless)]
    [InlineData("REQUIRE-CORP", EmbedderPolicy.RequireCorp)]
    [InlineData("unsafe-none", EmbedderPolicy.UnsafeNone)]
    [InlineData("nonsense", EmbedderPolicy.UnsafeNone)]
    public void TheEmbedderPolicyIsTheFirstTokenOfItsHeader(string value, EmbedderPolicy expected) =>
        Assert.Equal(expected, CrossOriginPolicy.EmbedderOf(Headers("cross-origin-embedder-policy", value)));

    [Fact]
    public void NoHeadersMeansNoPolicies()
    {
        Assert.Equal(EmbedderPolicy.UnsafeNone, CrossOriginPolicy.EmbedderOf(null));
        Assert.Equal(OpenerPolicy.UnsafeNone, CrossOriginPolicy.OpenerOf(null));
        Assert.False(CrossOriginPolicy.IsCrossOriginIsolated(null));
    }

    [Theory]
    [InlineData("same-origin", OpenerPolicy.SameOrigin)]
    [InlineData("same-origin-allow-popups", OpenerPolicy.SameOriginAllowPopups)]
    [InlineData("noopener-allow-popups", OpenerPolicy.NoopenerAllowPopups)]
    [InlineData("whatever", OpenerPolicy.UnsafeNone)]
    public void TheOpenerPolicyIsRead(string value, OpenerPolicy expected) =>
        Assert.Equal(expected, CrossOriginPolicy.OpenerOf(Headers("Cross-Origin-Opener-Policy", value)));

    [Fact]
    public void IsolationNeedsBothASameOriginOpenerPolicyAndAnEmbedderPolicy()
    {
        Dictionary<string, string[]> both = new() { ["Cross-Origin-Opener-Policy"] = ["same-origin"], ["Cross-Origin-Embedder-Policy"] = ["require-corp"] };
        Assert.True(CrossOriginPolicy.IsCrossOriginIsolated(both));
        Assert.False(CrossOriginPolicy.IsCrossOriginIsolated(Headers("Cross-Origin-Opener-Policy", "same-origin")));
        Assert.False(CrossOriginPolicy.IsCrossOriginIsolated(Headers("Cross-Origin-Embedder-Policy", "require-corp")));
    }

    [Theory]
    [InlineData("https://a.test/", "https://a.test/x.png", "same-origin", EmbedderPolicy.UnsafeNone, true)]
    [InlineData("https://a.test/", "https://b.test/x.png", "same-origin", EmbedderPolicy.UnsafeNone, false)]
    [InlineData("https://a.test/", "https://b.test/x.png", "cross-origin", EmbedderPolicy.RequireCorp, true)]
    [InlineData("https://a.test/", "https://b.test/x.png", "", EmbedderPolicy.RequireCorp, false)]
    [InlineData("https://a.test/", "https://b.test/x.png", "", EmbedderPolicy.Credentialless, true)]
    [InlineData("https://a.test/", "https://b.test/x.png", "", EmbedderPolicy.UnsafeNone, true)]
    [InlineData("https://www.a.test/", "https://img.a.test/x.png", "same-site", EmbedderPolicy.UnsafeNone, true)]
    [InlineData("https://www.a.test/", "https://img.b.test/x.png", "same-site", EmbedderPolicy.UnsafeNone, false)]
    [InlineData("http://www.a.test/", "https://img.a.test/x.png", "same-site", EmbedderPolicy.UnsafeNone, false)]
    [InlineData("https://a.co.uk/", "https://b.co.uk/x.png", "same-site", EmbedderPolicy.UnsafeNone, false)]
    public void AResourcePolicyOpensOrClosesAResponseToTheRequestingDocument(string requestor, string resource, string policy, EmbedderPolicy embedder, bool allowed)
    {
        var headers = policy.Length == 0 ? [] : Headers("Cross-Origin-Resource-Policy", policy);
        Assert.Equal(allowed, CrossOriginPolicy.ResourceAllows(new Uri(requestor), new Uri(resource), headers, embedder));
    }

    [Theory]
    [InlineData(EmbedderPolicy.UnsafeNone, "", "", false, true)]
    [InlineData(EmbedderPolicy.RequireCorp, "cross-origin", "require-corp", false, true)]
    [InlineData(EmbedderPolicy.RequireCorp, "cross-origin", "", false, false)]
    [InlineData(EmbedderPolicy.RequireCorp, "", "require-corp", false, false)]
    [InlineData(EmbedderPolicy.RequireCorp, "", "", true, true)]
    [InlineData(EmbedderPolicy.Credentialless, "", "credentialless", false, true)]
    public void AFrameOfAnotherOriginMustOptInUnderAnEmbedderPolicy(EmbedderPolicy embedder, string corp, string coep, bool credentialless, bool allowed)
    {
        Dictionary<string, string[]> headers = [];
        if (corp.Length > 0)
            headers["Cross-Origin-Resource-Policy"] = [corp];
        if (coep.Length > 0)
            headers["Cross-Origin-Embedder-Policy"] = [coep];

        Assert.Equal(allowed, CrossOriginPolicy.FrameAllowed(embedder, new Uri("https://a.test/"), new Uri("https://b.test/f.html"), headers, credentialless));
    }

    [Theory]
    [InlineData(OpenerPolicy.UnsafeNone, "https://a.test/", OpenerPolicy.UnsafeNone, "https://b.test/", true)]
    [InlineData(OpenerPolicy.SameOrigin, "https://a.test/", OpenerPolicy.SameOrigin, "https://a.test/x", true)]
    [InlineData(OpenerPolicy.SameOrigin, "https://a.test/", OpenerPolicy.SameOrigin, "https://b.test/", false)]
    [InlineData(OpenerPolicy.SameOrigin, "https://a.test/", OpenerPolicy.UnsafeNone, "https://a.test/", false)]
    [InlineData(OpenerPolicy.UnsafeNone, "https://a.test/", OpenerPolicy.SameOrigin, "https://a.test/", false)]
    [InlineData(OpenerPolicy.SameOriginAllowPopups, "https://a.test/", OpenerPolicy.UnsafeNone, "https://b.test/", true)]
    [InlineData(OpenerPolicy.UnsafeNone, "https://a.test/", OpenerPolicy.SameOriginAllowPopups, "https://b.test/", false)]
    [InlineData(OpenerPolicy.UnsafeNone, "https://a.test/", OpenerPolicy.NoopenerAllowPopups, "https://a.test/", false)]
    public void AnOpenedWindowKeepsItsOpenerOnlyWhenThePoliciesAndOriginsAgree(OpenerPolicy opener, string openerAddress, OpenerPolicy opened, string openedAddress, bool keeps) =>
        Assert.Equal(keeps, CrossOriginPolicy.KeepsOpener(opener, new Uri(openerAddress), opened, new Uri(openedAddress)));
}
