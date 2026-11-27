using PeachDrawing;

namespace PeachBrackets.Tests;

/// <summary>The HTML a token of a formula holds (an <c>mtext</c> with a <c>span</c> in it) is laid out as HTML, and the formula sets it as one box of that size.</summary>
public class FormulaHtmlContentTests
{
    private const string Style = "<style>.g{display:inline-block;width:10px;height:10px;background:rgb(0,128,0)}</style>";

    private static async Task<(HtmlDocument Document, int Green)> PaintAsync(string formula)
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(Style + "<p style='margin:0'>x " + formula + "</p>"));
        var canvas = await TestDocument.PaintAsync(context, document);
        var green = 0;
        for (var y = 0; y < 120; y++)
        {
            for (var x = 0; x < 300; x++)
            {
                var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
                if (r == 0 && g == 128 && b == 0) green++;
            }
        }

        return (document, green);
    }

    [Theory]
    [InlineData("<span class='g'></span>")]
    [InlineData("<span><span class='g'></span></span>")]
    [InlineData("<u><span class='g'></span></u>")]
    [InlineData("<em><span class='g'></span></em>")]
    [InlineData("<a href='#x'><span class='g'></span></a>")]
    public async Task TheHtmlInAToken_IsPainted(string content)
    {
        var (_, green) = await PaintAsync($"<math><mtext>{content}</mtext></math>");

        Assert.True(green > 40, $"the 10px square is drawn: {green} pixels");
    }

    [Fact]
    public async Task ATokenWithHtml_IsAsBigAsItsContent()
    {
        var (document, _) = await PaintAsync("<math><mtext id='t'><span class='g'></span></mtext></math>");

        var bounds = document.GetElementBounds("t")!.Value;

        Assert.Equal(7.5, bounds.Width, 1);
    }

    [Fact]
    public async Task GeneratedContentOfTheHtml_TakesPartInTheSize()
    {
        var (document, _) = await PaintAsync("<math><mtext id='t'><q><span class='g'></span></q></mtext></math>");

        // The two quotation marks are text beside the 10px (7.5pt) square.
        Assert.True(document.GetElementBounds("t")!.Value.Width > 15, "the quotes are counted");
    }

    [Fact]
    public async Task TheTokensAround_KeepTheirOrder_AfterOneIsLaidOutByTheBoxLayout()
    {
        var (document, _) = await PaintAsync("<math><mrow><mi id='a'>a</mi><mtext id='t'><span class='g'></span></mtext><mi id='b'>b</mi></mrow></math>");

        var a = document.GetElementBounds("a")!.Value;
        var t = document.GetElementBounds("t")!.Value;
        var b = document.GetElementBounds("b")!.Value;

        Assert.True(a.X < t.X && t.X < b.X, $"a {a.X}, t {t.X}, b {b.X}");
    }

    [Fact]
    public async Task APseudoElementRuleOfTheBlockAround_DoesNotReachIntoTheFormula()
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            "<style>.f::first-letter { background: rgb(255,0,0) } .l::first-line { background: rgb(255,0,0) }</style>"
            + "<p class='f' style='margin:0'><math><mtext>Hello<br/>World</mtext></math></p><p class='l' style='margin:0'><math><mtext>Hello<br/>World</mtext></math></p>"));
        var canvas = await TestDocument.PaintAsync(context, document);

        for (var y = 0; y < 120; y++)
        {
            for (var x = 0; x < 300; x++)
            {
                var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
                Assert.False(r == 255 && g == 0 && b == 0, $"red at {x},{y}");
            }
        }
    }
}

/// <summary>Text beside an element in a token is set with it, and an operator that holds elements has the default operator properties, not a dictionary entry.</summary>
public class FormulaMixedTokenContentTests
{
    private static async Task<double> WidthAsync(string token)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap($"<p><math id='m' style='font-size: 40px'><mn>p</mn>{token}<mn>p</mn></math></p>"));
        return document.GetElementBounds("m")!.Value.Width;
    }

    [Theory]
    [InlineData("<mtext>X<span></span></mtext>", "<mtext>X</mtext>")]
    [InlineData("<mtext><span></span>X</mtext>", "<mtext>X</mtext>")]
    public async Task TextBesideAnElementIsLaidOut(string mixed, string plain)
    {
        Assert.Equal(await WidthAsync(plain), await WidthAsync(mixed), 1);
    }

    [Fact]
    public async Task AnOperatorThatHoldsAnElementHasTheDefaultSpacing_NotTheDictionarysForItsText()
    {
        // "(" is a prefix operator with no space around it in the dictionary; with an element in it the default space (5/18 em each side) applies.
        var withDictionary = await WidthAsync("<mo>(</mo>");
        var withElement = await WidthAsync("<mo><span>(</span></mo>");

        Assert.True(withElement > withDictionary + 10, $"{withElement} against {withDictionary}");
    }
}
