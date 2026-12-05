using PeachBrackets.Navigation;

namespace PeachBrackets.Tests;

/// <summary>The session history a document keeps, used with no script host.</summary>
public class SessionHistoryTests
{
    private static Uri A(string path) => new("https://pub.test/" + path);

    [Fact]
    public void ANewHistoryHasTheOneEntry()
    {
        var history = new SessionHistory(A("a"));

        Assert.Equal(1, history.Length);
        Assert.Equal(0, history.Index);
        Assert.Equal(A("a"), history.Current.Address);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void PushingDropsTheEntriesAfterTheCurrentOne()
    {
        var history = new SessionHistory(A("a"));
        history.PushState(A("b"));
        history.PushState(A("c"));
        history.Go(-2);

        var pushed = history.PushState(A("d"), "state");

        Assert.Equal([A("a"), A("d")], history.Entries.Select(e => e.Address));
        Assert.Equal(1, history.Index);
        Assert.Equal("state", pushed.State);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void ReplacingChangesTheCurrentEntryAndKeepsItsKey()
    {
        var history = new SessionHistory(A("a"));
        var key = history.Current.Key;

        history.ReplaceState(A("a2"), 5);

        Assert.Equal(1, history.Length);
        Assert.Equal(A("a2"), history.Current.Address);
        Assert.Equal(5, history.Current.State);
        Assert.Equal(key, history.Current.Key);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, 0)]
    [InlineData(1, null)]
    [InlineData(-5, null)]
    public void GoMovesWithinTheListOnly(int delta, int? expectedIndex)
    {
        var history = new SessionHistory(A("a"));
        history.PushState(A("b"));
        history.PushState(A("c"));
        history.Go(-1);

        var moved = history.Go(delta == 1 ? 5 : delta);

        Assert.Equal(expectedIndex is not null, moved is not null);
        Assert.Equal(expectedIndex ?? 1, history.Index);
    }

    [Fact]
    public void ATraversalIsReportedWithWhetherOnlyTheFragmentChanged()
    {
        var history = new SessionHistory(A("a"));
        history.PushState(A("a#x"));
        history.PushState(A("b"));
        var seen = new List<HistoryTraversal>();
        history.Traversed += seen.Add;

        history.Back();
        history.Back();

        Assert.Equal(2, seen.Count);
        Assert.False(seen[0].FragmentOnly);
        Assert.True(seen[1].FragmentOnly);
        Assert.Equal(A("a#x"), seen[1].From.Address);
    }

    [Fact]
    public async Task ADocumentExposesItsHistoryAtItsAddress()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<p>x</p>", "<base href='https://pub.test/dir/page.html'>"), new HtmlDocumentOptions { MediaType = MediaType.Screen });

        Assert.Equal(new Uri("https://pub.test/dir/page.html"), document.History.Current.Address);
        Assert.Same(document.History, document.History);
    }
}
