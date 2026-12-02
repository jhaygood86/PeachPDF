using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>
/// The structural selectors answer from a per-parent index once a parent is wide, and a DOM change must retire that index: after any insertion,
/// removal or reorder of children, every answer is the one a plain walk over the siblings gives.
/// </summary>
public class DomSiblingSelectorMutationTests
{
    // Wider than the index threshold, with a text node between some items so elements and child nodes differ.
    private const int Width = 40;

    private static Document Parse()
    {
        var items = string.Concat(Enumerable.Range(0, Width).Select(i => $"<{(i % 3 == 0 ? "span" : "li")} id=i{i}>x</{(i % 3 == 0 ? "span" : "li")}>{(i % 7 == 6 ? "t" : "")}"));
        return Document.ParseHtmlUnsafe($"<!DOCTYPE html><html><body><ul id=u>{items}</ul></body></html>");
    }

    private static List<string> Elements(Element parent) => [.. parent.ChildNodes.OfType<Element>().Select(e => e.Id)];

    /// <summary>Checks every structural selector against what a walk over the element children says.</summary>
    private static void AssertAgreesWithAWalk(Document document)
    {
        var parent = document.GetElementById("u")!;
        var ids = Elements(parent);
        var tags = parent.ChildNodes.OfType<Element>().Select(e => e.LocalName).ToList();

        string[] Ids(string selector) => [.. document.QuerySelectorAll(selector).Select(e => e.Id)];

        Assert.Equal(ids.Where((_, i) => (i + 1) % 2 == 0), Ids("#u > :nth-child(even)"));
        Assert.Equal(ids.Where((_, i) => ids.Count - i == 3), Ids("#u > :nth-last-child(3)"));
        Assert.Equal(ids.Take(1), Ids("#u > :first-child"));
        Assert.Equal(ids.TakeLast(1), Ids("#u > :last-child"));
        Assert.Equal(ids.Where((_, i) => i > 0), Ids("#u > * + *"));
        Assert.Equal(ids.Where((_, i) => i > 0), Ids("#u > * ~ *"));
        Assert.Equal(ids.Where((_, i) => tags[..i].Count(t => t == tags[i]) % 2 == 1), Ids("#u > :nth-of-type(even)"));

        var liCount = tags.Count(t => t == "li");
        Assert.Equal(ids.Where((_, i) => tags[i] == "li" && tags[i..].Count(t => t == "li") == 1), Ids("#u > li:last-of-type"));
        Assert.True(liCount > 0);
        Assert.Equal(ids.Where((_, i) => i + 1 < ids.Count && tags[i + 1] == "li"), Ids("#u > :has(+ li)"));
    }

    [Fact]
    public void AnswersAreRightBeforeAnyChange()
    {
        AssertAgreesWithAWalk(Parse());
    }

    [Fact]
    public void AnInsertionShiftsEveryLaterPosition()
    {
        var document = Parse();
        AssertAgreesWithAWalk(document);

        var parent = document.GetElementById("u")!;
        var added = document.CreateElement("li");
        added.Id = "new";
        parent.InsertBefore(added, document.GetElementById("i10"));
        AssertAgreesWithAWalk(document);

        parent.AppendChild(document.CreateElement("span"));
        parent.InsertBefore(document.CreateElement("li"), parent.FirstChild);
        AssertAgreesWithAWalk(document);
    }

    [Fact]
    public void ARemovalShiftsEveryLaterPosition()
    {
        var document = Parse();
        AssertAgreesWithAWalk(document);

        document.GetElementById("i3")!.Remove();
        AssertAgreesWithAWalk(document);

        var parent = document.GetElementById("u")!;
        parent.RemoveChild(parent.FirstElementChild!);
        parent.RemoveChild(parent.LastElementChild!);
        AssertAgreesWithAWalk(document);
    }

    [Fact]
    public void AReorderWithTheSameCountAndEndsIsSeen()
    {
        var document = Parse();
        AssertAgreesWithAWalk(document);

        var parent = document.GetElementById("u")!;
        var a = document.GetElementById("i10")!;
        var b = document.GetElementById("i11")!;

        // Moving one middle child before another keeps the count and both ends.
        parent.InsertBefore(b, a);
        Assert.Equal(["i11", "i10"], Elements(parent).Skip(10).Take(2));
        AssertAgreesWithAWalk(document);
    }

    [Fact]
    public void AReplacementOfAllChildrenIsSeen()
    {
        var document = Parse();
        AssertAgreesWithAWalk(document);

        var parent = document.GetElementById("u")!;
        parent.InnerHtml = string.Concat(Enumerable.Range(0, 20).Select(i => $"<li id=n{i}>y</li>"));
        Assert.Equal(20, document.QuerySelectorAll("#u > :nth-child(n)").Count);
        Assert.Equal(["n1", "n3", "n5", "n7", "n9", "n11", "n13", "n15", "n17", "n19"], document.QuerySelectorAll("#u > :nth-child(even)").Select(e => e.Id));
    }
}
