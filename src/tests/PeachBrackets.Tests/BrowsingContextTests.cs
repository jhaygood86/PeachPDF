using PeachBrackets.Navigation;
using PeachBrackets.Security;

namespace PeachBrackets.Tests;

/// <summary>The browsing context tree: choosing the context a target names, and the sandbox rules for navigating one.</summary>
public class BrowsingContextTests
{
    private static (BrowsingContext Top, BrowsingContext A, BrowsingContext B, BrowsingContext Inner) Tree()
    {
        var top = new BrowsingContext("page");
        var a = top.CreateChild("a");
        var b = top.CreateChild("b");
        var inner = a.CreateChild("inner");
        return (top, a, b, inner);
    }

    [Fact]
    public void KeywordsChooseSelfParentAndTop_AndOtherKeywordsChooseNothing()
    {
        var (top, a, _, inner) = Tree();

        Assert.Same(inner, inner.ChooseNavigable(""));
        Assert.Same(inner, inner.ChooseNavigable("_SELF"));
        Assert.Same(a, inner.ChooseNavigable("_parent"));
        Assert.Same(top, top.ChooseNavigable("_parent"));
        Assert.Same(top, inner.ChooseNavigable("_top"));
        Assert.Null(inner.ChooseNavigable("_blank"));
        Assert.Null(inner.ChooseNavigable("nowhere"));
    }

    [Fact]
    public void ANameChoosesTheContextOfThatNameAnywhereInTheTree()
    {
        var (top, a, b, inner) = Tree();

        Assert.Same(b, inner.ChooseNavigable("b"));
        Assert.Same(inner, b.ChooseNavigable("inner"));
        Assert.Same(top, a.ChooseNavigable("page"));
    }

    [Fact]
    public void ADetachedContextAndItsFramesLeaveTheTree()
    {
        var (top, a, _, inner) = Tree();
        a.Detach();

        Assert.Null(top.ChooseNavigable("inner"));
        Assert.True(a.IsTop);
        Assert.Same(a, inner.Top);
        Assert.DoesNotContain(a, top.Children);
    }

    [Theory]
    [InlineData("", "inner", true)]
    [InlineData("", "a", false)]
    [InlineData("", "_top", false)]
    [InlineData("allow-top-navigation", "_top", true)]
    [InlineData("allow-top-navigation-by-user-activation", "_top", true)]
    [InlineData("allow-scripts", "b", false)]
    public void ASandboxedContextMayNavigateOnlyItselfItsFramesAndAllowedTopNavigation(string sandbox, string target, bool allowed)
    {
        var (top, a, _, inner) = Tree();
        var pages = new List<Uri>();
        foreach (var context in new[] { top, a, inner, top.Children[1] })
            context.Navigator = pages.Add;
        top.Navigator = null;
        inner.Sandboxing = Sandboxing.Parse(sandbox);

        var outcome = inner.Navigate(target, new Uri("https://x.test/"), userActivated: true);

        // An allowed navigation of the top-level context finds it has no navigator: the host loads that one.
        Assert.Equal(allowed ? (target == "_top" ? NavigationOutcome.NotNavigable : NavigationOutcome.Navigated) : NavigationOutcome.Blocked, outcome);
    }

    [Fact]
    public void NavigatingCallsTheNavigatorOfTheChosenContextOnly()
    {
        var (_, a, b, _) = Tree();
        var seen = new List<string>();
        a.Navigator = address => seen.Add("a " + address);
        b.Navigator = address => seen.Add("b " + address);

        Assert.Equal(NavigationOutcome.Navigated, a.Navigate("b", new Uri("https://x.test/p"), userActivated: false));
        Assert.Equal(NavigationOutcome.NoContext, a.Navigate("_blank", new Uri("https://x.test/p"), userActivated: false));
        Assert.Equal(["b https://x.test/p"], seen);
    }

    [Fact]
    public void AnAuxiliaryContextKnowsItsOpenerIsFoundByNameAndTellsTheHostWhenItOpensAndCloses()
    {
        var (top, a, _, _) = Tree();
        var announced = new List<BrowsingContext>();
        var closed = new List<BrowsingContext>();
        top.AuxiliaryOpened += announced.Add;

        var popup = a.OpenAuxiliary("pop", new Uri("https://x.test/p"))!;
        popup.Closing += closed.Add;

        Assert.Same(popup, Assert.Single(announced));
        Assert.True(popup.IsAuxiliary && popup.IsTop);
        Assert.Same(a, popup.Opener);
        Assert.Same(popup, top.ChooseNavigable("pop"));
        Assert.Same(popup, a.ChooseNavigable("pop"));

        Assert.True(popup.Close());
        Assert.False(popup.Close());
        Assert.True(popup.IsClosed);
        Assert.Same(popup, Assert.Single(closed));
        Assert.Null(top.ChooseNavigable("pop"));
        Assert.False(top.Close());
    }

    [Fact]
    public void SeveringTheOpenerRemovesTheNameTheOpenerAndTheLookupButOnlyOnce()
    {
        var (top, a, _, _) = Tree();
        var popup = a.OpenAuxiliary("pop", new Uri("https://x.test/p"))!;
        var quiet = a.OpenAuxiliary("quiet", noOpener: true)!;

        Assert.True(popup.SeverOpener());
        Assert.Null(popup.Opener);
        Assert.Equal(string.Empty, popup.Name);
        Assert.True(popup.OpenerSevered);
        Assert.Null(top.ChooseNavigable("pop"));
        Assert.False(popup.SeverOpener());
        Assert.False(quiet.SeverOpener());
        Assert.False(quiet.OpenerSevered);
        Assert.False(top.SeverOpener());
    }

    [Fact]
    public void ANoOpenerContextIsNotFoundByNameAndASandboxMayForbidOrPropagate()
    {
        var (top, a, _, _) = Tree();
        var quiet = a.OpenAuxiliary("quiet", noOpener: true)!;
        Assert.Null(quiet.Opener);
        Assert.Null(top.ChooseNavigable("quiet"));

        a.Sandboxing = Sandboxing.Parse("allow-scripts");
        Assert.Null(a.OpenAuxiliary("blocked"));

        a.Sandboxing = Sandboxing.Parse("allow-scripts allow-popups");
        Assert.Equal(a.Sandboxing, a.OpenAuxiliary("kept")!.Sandboxing);

        a.Sandboxing = Sandboxing.Parse("allow-scripts allow-popups allow-popups-to-escape-sandbox");
        Assert.Equal(SandboxingFlags.None, a.OpenAuxiliary("escaped")!.Sandboxing);
    }
}
