using PeachBrackets.Security;

namespace PeachBrackets.Tests;

/// <summary>The public suffix rules that decide what a site is and how far <c>document.domain</c> may be relaxed.</summary>
public class PublicSuffixTests
{
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("a.b.example.com", "example.com")]
    [InlineData("www.example.co.uk", "example.co.uk")]
    [InlineData("a.example.com.au", "example.com.au")]
    [InlineData("someone.github.io", "someone.github.io")]
    [InlineData("x.someone.github.io", "someone.github.io")]
    [InlineData("foo.bar.ck", "foo.bar.ck")]
    [InlineData("www.ck", "www.ck")]
    [InlineData("a.www.ck", "www.ck")]
    [InlineData("localhost", "localhost")]
    [InlineData("192.168.0.1", "192.168.0.1")]
    [InlineData("web-platform.test", "web-platform.test")]
    [InlineData("www.web-platform.test", "web-platform.test")]
    public void TheRegistrableDomainIsOneLabelBeyondThePublicSuffix(string host, string expected)
    {
        Assert.Equal(expected, PublicSuffix.RegistrableDomain(host));
    }

    [Theory]

    [InlineData("co.uk")]
    [InlineData("github.io")]
    [InlineData("bar.ck")]
    public void APublicSuffixHasNoRegistrableDomain(string host)
    {
        Assert.True(PublicSuffix.IsPublicSuffix(host));
        Assert.Null(PublicSuffix.RegistrableDomain(host));
    }

    [Theory]
    [InlineData("a.example.co.uk", "example.co.uk", true)]
    [InlineData("a.example.co.uk", "co.uk", false)]
    [InlineData("a.example.co.uk", "uk", false)]
    [InlineData("a.someone.github.io", "github.io", false)]
    [InlineData("a.someone.github.io", "someone.github.io", true)]
    [InlineData("a.example.com", "other.com", false)]
    [InlineData("localhost", "localhost", true)]
    [InlineData("10.0.0.1", "10.0.0.1", false)]
    public void ADocumentMayRelaxItsDomainToAnyNonSuffixItsHostEndsWith(string host, string domain, bool allowed)
    {
        Assert.Equal(allowed, PublicSuffix.MayRelaxTo(host, domain));
    }

    [Fact]
    public void RulesAHostAddsJoinTheBuiltInOnesAndKeepTheirSyntax()
    {
        PublicSuffix.Add(["// comment", "", "test.zz", "*.wild.zz", "!ok.wild.zz"]);

        Assert.Equal("a.test.zz", PublicSuffix.RegistrableDomain("x.a.test.zz"));
        Assert.Equal("x.a.wild.zz", PublicSuffix.RegistrableDomain("x.a.wild.zz"));
        Assert.True(PublicSuffix.IsPublicSuffix("com"));
        Assert.Equal("ok.wild.zz", PublicSuffix.RegistrableDomain("ok.wild.zz"));
        Assert.Equal("example.co.uk", PublicSuffix.RegistrableDomain("www.example.co.uk"));
    }
}
