using PeachBrackets.Security;

namespace PeachBrackets.Tests;

/// <summary>The referrer a request carries under each policy, and which features a document and its frames may use.</summary>
public class ReferrerAndPermissionsTests
{
    private static readonly Uri Page = new("https://pub.test/dir/page.html?q=1#frag");

    [Theory]
    [InlineData("no-referrer", "https://pub.test/x", null)]
    [InlineData("no-referrer", "https://other.test/x", null)]
    [InlineData("origin", "https://pub.test/x", "https://pub.test/")]
    [InlineData("origin", "http://other.test/x", "https://pub.test/")]
    [InlineData("same-origin", "https://pub.test/x", "https://pub.test/dir/page.html?q=1")]
    [InlineData("same-origin", "https://other.test/x", null)]
    [InlineData("unsafe-url", "http://other.test/x", "https://pub.test/dir/page.html?q=1")]
    [InlineData("no-referrer-when-downgrade", "https://other.test/x", "https://pub.test/dir/page.html?q=1")]
    [InlineData("no-referrer-when-downgrade", "http://other.test/x", null)]
    [InlineData("strict-origin", "https://other.test/x", "https://pub.test/")]
    [InlineData("strict-origin", "http://other.test/x", null)]
    [InlineData("origin-when-cross-origin", "https://pub.test/x", "https://pub.test/dir/page.html?q=1")]
    [InlineData("origin-when-cross-origin", "http://other.test/x", "https://pub.test/")]
    [InlineData("strict-origin-when-cross-origin", "https://pub.test/x", "https://pub.test/dir/page.html?q=1")]
    [InlineData("strict-origin-when-cross-origin", "https://other.test/x", "https://pub.test/")]
    [InlineData("strict-origin-when-cross-origin", "http://other.test/x", null)]
    [InlineData("", "https://other.test/x", "https://pub.test/")]
    [InlineData("", "http://other.test/x", null)]
    public void TheReferrerFollowsThePolicy(string policy, string target, string? expected)
    {
        var parsed = Referrers.Parse(policy) ?? ReferrerPolicy.Default;

        Assert.Equal(expected, Referrers.ReferrerFor(parsed, Page, new Uri(target))?.AbsoluteUri);
    }

    [Fact]
    public void ACredentialedOrLongOrLocalDocumentSendsLess()
    {
        Assert.Equal("https://pub.test/p", Referrers.ReferrerFor(ReferrerPolicy.UnsafeUrl, new Uri("https://u:p@pub.test/p#f"), new Uri("https://pub.test/"))?.AbsoluteUri);
        Assert.Equal("https://pub.test/", Referrers.ReferrerFor(ReferrerPolicy.UnsafeUrl, new Uri("https://pub.test/" + new string('a', 5000)), new Uri("https://pub.test/"))?.AbsoluteUri);
        Assert.Null(Referrers.ReferrerFor(ReferrerPolicy.UnsafeUrl, new Uri("about:blank"), new Uri("https://pub.test/")));
        Assert.Null(Referrers.ReferrerFor(ReferrerPolicy.UnsafeUrl, null, new Uri("https://pub.test/")));
        Assert.Equal("http://localhost/p", Referrers.ReferrerFor(ReferrerPolicy.NoReferrerWhenDowngrade, new Uri("http://localhost/p"), new Uri("https://other.test/"))?.AbsoluteUri);
    }

    [Theory]
    [InlineData("no-referrer", ReferrerPolicy.NoReferrer)]
    [InlineData("origin, unsafe-url", ReferrerPolicy.UnsafeUrl)]
    [InlineData("unsafe-url, bogus", ReferrerPolicy.UnsafeUrl)]
    [InlineData("ORIGIN", ReferrerPolicy.Origin)]
    public void TheLastValidTokenIsThePolicy(string value, ReferrerPolicy expected) => Assert.Equal(expected, Referrers.Parse(value));

    [Fact]
    public void AnUnknownOrMissingValueIsNoPolicy()
    {
        Assert.Null(Referrers.Parse("bogus"));
        Assert.Null(Referrers.Parse(null));
        Assert.Null(Referrers.Parse(""));
    }

    private static readonly Uri Top = new("https://pub.test/page.html");
    private static readonly Uri Same = new("https://pub.test/frame.html");
    private static readonly Uri Cross = new("https://other.test/frame.html");

    [Fact]
    public void ATopLevelDocumentHasItsFeaturesForItsOwnOriginUnlessItsHeaderSaysOtherwise()
    {
        var open = PermissionsPolicy.ForTopLevel(Top, null);
        Assert.True(open.IsAllowed("geolocation"));
        Assert.False(open.IsAllowedFor("geolocation", Cross));

        var header = PermissionsPolicy.ForTopLevel(Top, "geolocation=(), camera=*, microphone=(self \"https://other.test\"), fullscreen=self");
        Assert.False(header.IsAllowed("geolocation"));
        Assert.True(header.IsAllowed("camera"));
        Assert.True(header.IsAllowedFor("camera", Cross));
        Assert.True(header.IsAllowed("microphone"));
        Assert.True(header.IsAllowedFor("microphone", Cross));
        Assert.False(header.IsAllowedFor("microphone", new Uri("https://third.test/")));
        Assert.True(header.IsAllowed("fullscreen"));
        Assert.Contains("geolocation", header.Features);
    }

    [Fact]
    public void AFrameNeedsTheEmbedderToAllowIt_AndItsOwnAllowAttributeForAnotherOrigin()
    {
        var top = PermissionsPolicy.ForTopLevel(Top, null);

        Assert.True(top.ForFrame(Same, null, null, false, Same).IsAllowed("geolocation"));
        Assert.False(top.ForFrame(Cross, null, null, false, Cross).IsAllowed("geolocation"));
        Assert.True(top.ForFrame(Cross, null, "geolocation", false, Cross).IsAllowed("geolocation"));
        Assert.True(top.ForFrame(Cross, null, "geolocation *", false, Cross).IsAllowed("geolocation"));
        Assert.True(top.ForFrame(Cross, null, "geolocation https://other.test", false, Cross).IsAllowed("geolocation"));
        Assert.False(top.ForFrame(Cross, null, "geolocation 'none'", false, Cross).IsAllowed("geolocation"));
        Assert.False(top.ForFrame(Cross, null, "camera", false, Cross).IsAllowed("geolocation"));
        Assert.True(top.ForFrame(Cross, null, null, true, Cross).IsAllowed("fullscreen"));
        // 'src' is the address of the frame, which a redirect may have moved elsewhere.
        Assert.False(top.ForFrame(Cross, null, "geolocation", false, Same).IsAllowed("geolocation"));
    }

    [Fact]
    public void ANestedFrameNeedsEveryDocumentAboveItToLetTheFeatureThrough()
    {
        var blocking = PermissionsPolicy.ForTopLevel(Top, "geolocation=(self)");
        var middle = blocking.ForFrame(Same, null, null, false, Same);
        var inner = middle.ForFrame(Same, null, "geolocation *", false, Same);

        Assert.True(middle.IsAllowed("geolocation"));
        Assert.True(inner.IsAllowed("geolocation"));

        var outerCross = blocking.ForFrame(Cross, null, "geolocation", false, Cross);
        Assert.False(outerCross.IsAllowed("geolocation"));
        Assert.False(outerCross.ForFrame(Cross, null, "geolocation *", false, Cross).IsAllowed("geolocation"));
    }

    [Fact]
    public void AFramesOwnHeaderCanOnlyNarrowWhatItReceived()
    {
        var top = PermissionsPolicy.ForTopLevel(Top, null);

        Assert.False(top.ForFrame(Same, "camera=()", null, false, Same).IsAllowed("camera"));
        Assert.True(top.ForFrame(Same, "camera=()", null, false, Same).IsAllowed("microphone"));
    }

    [Theory]
    [InlineData("http://[::1]/p")]
    [InlineData("http://127.0.0.2/p")]
    public void ALoopbackSourceIsTrustworthyAndSoNotSentToAnInsecureDestination(string source) =>
        Assert.Null(Referrers.ReferrerFor(ReferrerPolicy.NoReferrerWhenDowngrade, new Uri(source), new Uri("http://other.test/")));
}
