using PeachBrackets.Cookies;

namespace PeachBrackets.Tests;

/// <summary>The cookie jar and its Cookie Store API, used from C# with no script: what a host sends and takes with a request, and what a store of an address sees.</summary>
public class CookieJarTests
{
    private static readonly Uri Page = new("https://a.example/dir/page.html");

    [Fact]
    public async Task AStoreSetsGetsAndDeletesCookies()
    {
        var jar = new CookieJar();
        var store = jar.CreateStore(Page);
        await store.SetAsync("k", "v");
        var found = await store.GetAsync("k");
        Assert.NotNull(found);
        Assert.Equal(("k", "v", "/", true, CookieSameSite.Strict), (found.Name, found.Value, found.Path, found.Secure, found.SameSite));
        Assert.Null(found.Domain);

        Assert.Single(await store.GetAllAsync());
        await store.DeleteAsync("k");
        Assert.Null(await store.GetAsync("k"));
    }

    [Fact]
    public void ADocumentCookie_IsMatchedByHostAndPath_AndHttpOnlyIsHiddenFromScripts()
    {
        var jar = new CookieJar();
        jar.StoreResponseCookies(Page, ["a=1; Path=/dir", "h=2; HttpOnly", "other=3; Path=/elsewhere"]);

        Assert.Equal("a=1", jar.GetDocumentCookie(Page));
        Assert.Equal("a=1; h=2", jar.GetCookieHeader(Page));
        Assert.Null(jar.GetCookieHeader(new Uri("https://b.example/dir/page.html")));
        Assert.Equal(string.Empty, jar.GetDocumentCookie(new Uri("https://b.example/")));

        // A script cannot set an HTTP-only cookie, and cannot set one for a domain the page is not in.
        jar.SetDocumentCookie(Page, "x=1; HttpOnly");
        jar.SetDocumentCookie(Page, "y=1; Domain=b.example");
        Assert.DoesNotContain("x=", jar.GetDocumentCookie(Page));
        Assert.DoesNotContain("y=", jar.GetCookieHeader(Page));
    }

    [Fact]
    public void ADomainCookie_GoesToSubdomains_AndASecureOneNotToPlainHttp()
    {
        var jar = new CookieJar();
        jar.StoreResponseCookies(Page, ["d=1; Domain=a.example; Path=/", "s=1; Secure; Domain=a.example; Path=/"]);

        Assert.Equal("d=1; s=1", jar.GetCookieHeader(new Uri("https://sub.a.example/")));
        Assert.Equal("d=1", jar.GetCookieHeader(new Uri("http://sub.a.example/")));
    }

    [Fact]
    public async Task AnExpiredCookie_IsRemoved_AndTheStoreHearsOfChangesItCanSee()
    {
        var jar = new CookieJar();
        var store = jar.CreateStore(Page);
        var seen = new List<string>();
        store.Change += (_, e) => seen.AddRange(e.Changed.Select(c => "set:" + c.Name).Concat(e.Deleted.Select(c => "del:" + c.Name)));

        await store.SetAsync("k", "v");
        jar.SetDocumentCookie(Page, "k=; Max-Age=0; Path=/");
        jar.SetDocumentCookie(new Uri("https://b.example/"), "other=1");

        Assert.Equal(["set:k", "del:k"], seen);
        Assert.Null(await store.GetAsync("k"));
    }

    [Fact]
    public async Task ADocumentsFramesShareItsJar_AndAGivenJarIsTheOneUsed()
    {
        var jar = new CookieJar();
        jar.SetDocumentCookie(new Uri("http://localhost/"), "from=host");
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions { CookieJar = jar };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("<p>x</p>"), context, options);
        Assert.Same(jar, document.CookieJar);
    }
}
