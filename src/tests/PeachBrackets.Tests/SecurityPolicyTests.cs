using PeachBrackets.Security;

namespace PeachBrackets.Tests;

/// <summary>The public pieces of the frame security model: sandboxing flags and the framing directives of Content Security Policy.</summary>
public class SecurityPolicyTests
{
    private static ContentSecurityPolicyList Policy(string text, string header = "Content-Security-Policy") =>
        ContentSecurityPolicyList.Parse([new KeyValuePair<string, string[]>(header, [text])]);

    private static readonly Uri Self = new("https://pub.test/page.html");

    [Fact]
    public void NoSandboxAttribute_SetsNoFlags_AndAnEmptyOneSetsAll()
    {
        Assert.Equal(SandboxingFlags.None, Sandboxing.Parse(null));
        Assert.Equal(SandboxingFlags.All, Sandboxing.Parse(""));
        Assert.False(Sandboxing.Parse("").AllowsScripts());
        Assert.False(Sandboxing.Parse("").KeepsOrigin());
    }

    [Theory]
    [InlineData("allow-scripts", SandboxingFlags.Scripts | SandboxingFlags.AutomaticFeatures)]
    [InlineData("ALLOW-SAME-ORIGIN", SandboxingFlags.Origin)]
    [InlineData("allow-forms", SandboxingFlags.Forms)]
    [InlineData("allow-popups", SandboxingFlags.AuxiliaryNavigation)]
    [InlineData("allow-popups-to-escape-sandbox", SandboxingFlags.PropagatesToAuxiliaryBrowsingContexts)]
    [InlineData("allow-top-navigation", SandboxingFlags.TopLevelNavigation | SandboxingFlags.TopLevelNavigationWithUserActivation)]
    [InlineData("allow-top-navigation-by-user-activation", SandboxingFlags.TopLevelNavigationWithUserActivation)]
    [InlineData("allow-modals", SandboxingFlags.Modals)]
    [InlineData("allow-downloads", SandboxingFlags.Downloads)]
    [InlineData("allow-unknown-thing", SandboxingFlags.None)]
    public void AKeywordLiftsItsFlags(string keyword, SandboxingFlags lifted) =>
        Assert.Equal(SandboxingFlags.All & ~lifted, Sandboxing.Parse(keyword));

    [Theory]
    [InlineData(null, false, true)]
    [InlineData("", false, false)]
    [InlineData("", true, false)]
    [InlineData("allow-top-navigation", false, true)]
    [InlineData("allow-top-navigation-by-user-activation", false, false)]
    [InlineData("allow-top-navigation-by-user-activation", true, true)]
    public void TopNavigationNeedsItsKeywordAndForTheActivationOneAClick(string? sandbox, bool userActivated, bool allowed) =>
        Assert.Equal(allowed, Sandboxing.Parse(sandbox).AllowsTopNavigation(userActivated));

    [Fact]
    public void KeywordsAddUp_AndNamesListWhatIsSet()
    {
        var flags = Sandboxing.Parse(" allow-scripts\tallow-same-origin\n");
        Assert.True(flags.AllowsScripts());
        Assert.True(flags.KeepsOrigin());
        Assert.DoesNotContain("Scripts", flags.Names());
        Assert.Contains("Forms", flags.Names());
    }

    [Theory]
    [InlineData("frame-src https://a.test", "https://a.test/x", true)]
    [InlineData("frame-src https://a.test", "https://b.test/x", false)]
    [InlineData("frame-src https://a.test", "http://a.test/x", false)]
    [InlineData("frame-src http://a.test", "https://a.test/x", true)]
    [InlineData("frame-src a.test", "https://a.test/x", true)]
    [InlineData("frame-src *.a.test", "https://x.a.test/", true)]
    [InlineData("frame-src *.a.test", "https://a.test/", false)]
    [InlineData("frame-src https://a.test:8443", "https://a.test:8443/", true)]
    [InlineData("frame-src https://a.test:8443", "https://a.test/", false)]
    [InlineData("frame-src https://a.test:*", "https://a.test:99/", true)]
    [InlineData("frame-src https:", "https://z.test/", true)]
    [InlineData("frame-src https:", "http://z.test/", false)]
    [InlineData("frame-src 'self'", "https://pub.test/other", true)]
    [InlineData("frame-src 'self'", "https://a.test/other", false)]
    [InlineData("frame-src *", "https://a.test/", true)]
    [InlineData("frame-src *", "data:text/html,x", false)]
    [InlineData("frame-src data:", "data:text/html,x", true)]
    [InlineData("frame-src 'none'", "https://a.test/", false)]
    [InlineData("frame-src", "https://a.test/", false)]
    [InlineData("frame-src https://a.test/dir/", "https://a.test/dir/page", true)]
    [InlineData("frame-src https://a.test/dir/", "https://a.test/other", false)]
    [InlineData("frame-src https://a.test/page", "https://a.test/page", true)]
    [InlineData("frame-src https://a.test/page", "https://a.test/page2", false)]
    [InlineData("child-src https://a.test", "https://b.test/", false)]
    [InlineData("default-src https://a.test", "https://b.test/", false)]
    [InlineData("default-src https://a.test; frame-src https://b.test", "https://b.test/", true)]
    [InlineData("default-src https://a.test; child-src https://b.test", "https://b.test/", true)]
    [InlineData("img-src 'none'", "https://b.test/", true)]
    public void FrameSource_FollowsTheSourceListAndItsFallbacks(string policy, string url, bool allowed) =>
        Assert.Equal(allowed, Policy(policy).AllowsFrameSource(new Uri(url), Self));

    [Fact]
    public void EveryEnforcedPolicyMustAllow_AndReportOnlyNeverBlocks()
    {
        var both = ContentSecurityPolicyList.Parse([new("Content-Security-Policy", ["frame-src https://a.test, frame-src https://b.test"])]);
        Assert.False(both.AllowsFrameSource(new Uri("https://a.test/"), Self));

        Assert.True(Policy("frame-src 'none'", "Content-Security-Policy-Report-Only").AllowsFrameSource(new Uri("https://a.test/"), Self));
        Assert.True(Policy("frame-src 'none'", "X-Other").IsEmpty);
    }

    [Fact]
    public void AMetaPolicy_DoesNotCarryFrameAncestorsOrSandbox()
    {
        var meta = ContentSecurityPolicyList.Parse(null, ["frame-ancestors 'none'; sandbox; frame-src https://a.test"]);

        Assert.False(meta.HasFrameAncestors);
        Assert.Null(meta.Sandbox);
        Assert.True(meta.AllowsFrameAncestors(Self, [new Uri("https://x.test/")]));
        Assert.False(meta.AllowsFrameSource(new Uri("https://b.test/"), Self));
    }

    [Theory]
    [InlineData("frame-ancestors 'none'", "https://pub.test/", false)]
    [InlineData("frame-ancestors 'self'", "https://frames.test/", true)]
    [InlineData("frame-ancestors https://pub.test", "https://pub.test/deep/page", true)]
    [InlineData("frame-ancestors https://*.test", "https://pub.test/", true)]
    [InlineData("frame-ancestors https://other.test", "https://pub.test/", false)]
    [InlineData("frame-ancestors *", "https://pub.test/", true)]
    public void FrameAncestors_AreMatchedAgainstEachAncestorWithoutItsPath(string policy, string ancestor, bool allowed) =>
        Assert.Equal(allowed, Policy(policy).AllowsFrameAncestors(new Uri("https://frames.test/f.html"), [new Uri(ancestor)]));

    [Fact]
    public void EveryAncestorMustMatch_AndOneWithNoOriginMatchesNothing()
    {
        var policy = Policy("frame-ancestors https://pub.test");
        var resource = new Uri("https://frames.test/f.html");

        Assert.True(policy.AllowsFrameAncestors(resource, [new Uri("https://pub.test/a"), new Uri("https://pub.test/b")]));
        Assert.False(policy.AllowsFrameAncestors(resource, [new Uri("https://pub.test/a"), new Uri("https://evil.test/")]));
        Assert.False(policy.AllowsFrameAncestors(resource, [null]));
        Assert.True(Policy("frame-src 'none'").AllowsFrameAncestors(resource, [null]));
        Assert.True(policy.HasFrameAncestors);
    }

    [Fact]
    public void TheSandboxDirective_IsTheFlagsOfItsKeywords_AndPoliciesAddUp()
    {
        Assert.Null(Policy("frame-src *").Sandbox);
        Assert.Equal(SandboxingFlags.All, Policy("sandbox").Sandbox);
        Assert.Equal(Sandboxing.Parse("allow-scripts"), Policy("sandbox allow-scripts; img-src *").Sandbox);

        var two = ContentSecurityPolicyList.Parse([new("Content-Security-Policy", ["sandbox allow-scripts allow-forms, sandbox allow-scripts"])]);
        Assert.Equal(Sandboxing.Parse("allow-scripts"), two.Sandbox);
        Assert.Null(Policy("sandbox", "Content-Security-Policy-Report-Only").Sandbox);
    }
}
