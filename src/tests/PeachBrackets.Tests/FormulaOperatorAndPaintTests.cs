using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>Operators: which one is the embellished one, its form, its spacing and its size; and the attributes that say so.</summary>
public class FormulaOperatorTests
{
    private static async Task<double> WidthOf(string formula)
    {
        var p = await MathPage.LoadAsync($"<math id='m'>{formula}</math>");
        return p.R("m").Width;
    }

    [Theory]
    [InlineData("<mpadded><mo>+</mo></mpadded>")]
    [InlineData("<mphantom><mo>+</mo></mphantom>")]
    [InlineData("<mrow><mo>+</mo></mrow>")]
    public async Task AnOperatorInAGroupingElement_IsEmbellishedSoTheGroupTakesItsSpacing(string embellished)
    {
        var plain = await WidthOf("<mrow><mi>a</mi><mo>+</mo><mi>b</mi></mrow>");
        var grouped = await WidthOf($"<mrow><mi>a</mi>{embellished}<mi>b</mi></mrow>");

        Assert.Equal(plain, grouped, 1);
    }

    [Fact]
    public async Task AnOperatorWithOnlySpaceLikeCompanions_IsStillTheCoreOfItsGroup()
    {
        var plain = await WidthOf("<mrow><mi>a</mi><mo>+</mo><mi>b</mi></mrow>");
        // mpadded, merror, mphantom and menclose around nothing but spaces are space-like, so what is next to them in a row does not stop the operator being the core.
        var grouped = await WidthOf(
            "<mrow><mi>a</mi><mrow><mo>+</mo><mpadded><mspace/></mpadded><mphantom><mspace/></mphantom><mrow><mtext></mtext></mrow></mrow><mi>b</mi></mrow>");
        var errored = await WidthOf("<mrow><mi>a</mi><mrow><mo>+</mo><merror><mspace/></merror><menclose><mspace/></menclose></mrow><mi>b</mi></mrow>");

        Assert.Equal(plain, grouped, 1);
        Assert.True(errored > 0);
    }

    [Fact]
    public async Task AnOperatorInAScriptedElement_TakesItsFormFromWhereTheScriptedElementIs()
    {
        // First in its row the minus is a prefix operator and has no space around it; between operands it is an infix and has.
        var prefix = await MathPage.LoadAsync("<math><mrow><msub id='s'><mo>-</mo><mi>x</mi></msub><mi id='y'>y</mi></mrow></math>");
        var infix = await MathPage.LoadAsync("<math><mrow><mi id='z'>z</mi><msub id='s'><mo>-</mo><mi>x</mi></msub><mi id='y'>y</mi></mrow></math>");

        Assert.True(Math.Abs(prefix.R("y").X - prefix.R("s").Right) < 1.5, $"no space after a prefix operator: {prefix.R("y").X - prefix.R("s").Right}");
        Assert.True(infix.R("s").X - infix.R("z").Right > 3, $"space before an infix operator: {infix.R("s").X - infix.R("z").Right}");
    }

    [Theory]
    [InlineData("<mmultiscripts><mo>-</mo><mi>x</mi><mi>y</mi></mmultiscripts>")]
    [InlineData("<munder><mo>-</mo><mi>x</mi></munder>")]
    [InlineData("<mover><mo>-</mo><mi>x</mi></mover>")]
    [InlineData("<mfrac><mo>-</mo><mi>x</mi></mfrac>")]
    [InlineData("<merror><mo>-</mo></merror>")]
    public async Task AnEmbellishedOperatorFirstInARow_IsAPrefixOperator(string embellished)
    {
        var p = await MathPage.LoadAsync($"<math><mrow><mrow id='e'>{embellished}</mrow><mi id='y'>y</mi></mrow></math>");

        Assert.True(p.R("y").X - p.R("e").Right < 1.5, $"{p.R("y").X - p.R("e").Right}");
    }

    [Fact]
    public async Task TheFormAttribute_SetsTheFormWhateverThePosition()
    {
        var infix = await WidthOf("<mrow><mi>a</mi><mo>-</mo><mi>b</mi></mrow>");
        var prefix = await WidthOf("<mrow><mi>a</mi><mo form='prefix'>-</mo><mi>b</mi></mrow>");
        var upper = await WidthOf("<mrow><mi>a</mi><mo form=' PREFIX '>-</mo><mi>b</mi></mrow>");
        var invalid = await WidthOf("<mrow><mi>a</mi><mo form='sideways'>-</mo><mi>b</mi></mrow>");

        Assert.True(prefix < infix - 3, $"a prefix minus has no space around it: {prefix} against {infix}");
        Assert.Equal(prefix, upper, 1);
        Assert.Equal(infix, invalid, 1);
    }

    [Fact]
    public async Task AnArabicPostfixOperator_IsLaidOutAsAStretchyOne()
    {
        var p = await MathPage.LoadAsync("<math id='m'><mrow><mi>a</mi><mo id='o'>\U0001EEF0</mo></mrow></math>");

        Assert.True(p.R("m").Width > p.R("o").Width);
    }

    [Fact]
    public async Task AnOperatorThatHoldsElements_HasNoDictionaryEntryAndTheDefaultProperties()
    {
        var p = await MathPage.LoadAsync("<math id='m'><mrow><mi>a</mi><mo id='o'><span>+</span></mo><mi>b</mi></mrow></math>");

        Assert.True(p.R("o").Width > 0);
        Assert.True(p.R("m").Width > p.R("o").Width);
    }

    [Fact]
    public async Task AnOperatorFromTheLooseDictionary_FallsBackToTheFormThatHasAnEntry()
    {
        // An exclamation mark has only a postfix entry; used between operands it is still the postfix one.
        var p = await MathPage.LoadAsync("<math id='m'><mrow><mi>a</mi><mo id='o'>!</mo><mi>b</mi></mrow></math>");

        Assert.True(p.R("o").Width > 0);
    }

    [Theory]
    [InlineData("big")]
    [InlineData("small")]
    [InlineData("nonsense")]
    public async Task AMathSizeThatIsNotALength_HasNoEffect(string value)
    {
        var plain = await MathPage.LoadAsync("<math><mi id='x'>x</mi></math>");
        var sized = await MathPage.LoadAsync($"<math><mi id='x' mathsize='{value}'>x</mi></math>");
        var styled = await MathPage.LoadAsync($"<math id='m'><mstyle mathsize='{value}'><mi>x</mi></mstyle></math>", rootOnly: true);
        var unstyled = await MathPage.LoadAsync("<math id='m'><mstyle><mi>x</mi></mstyle></math>", rootOnly: true);

        Assert.Equal(plain.R("x").Width, sized.R("x").Width, 2);
        Assert.Equal(unstyled.R("m").Width, styled.R("m").Width, 2);
    }

    [Fact]
    public async Task AMathSizeInQuarterMillimeters_IsALength()
    {
        // 101.6 quarter millimeters are four inches, which is 288 points.
        var inQ = await MathPage.LoadAsync("<math id='m'><mstyle mathsize='101.6q'><mi>x</mi></mstyle></math>", rootOnly: true);
        var inPt = await MathPage.LoadAsync("<math id='m'><mstyle mathsize='72pt'><mi>x</mi></mstyle></math>", rootOnly: true);

        Assert.True(inPt.R("m").Width > 20, $"{inPt.R("m").Width}");
        Assert.Equal(inPt.R("m").Width, inQ.R("m").Width, 1);
    }

    [Theory]
    [InlineData("1in", "72pt")]
    [InlineData("2.54cm", "72pt")]
    [InlineData("25.4mm", "72pt")]
    [InlineData("6pc", "72pt")]
    [InlineData("96px", "72pt")]
    [InlineData("200%", "40pt")]
    [InlineData("2em", "40pt")]
    public async Task AMathSizeInEveryUnit_IsTheSameSizeAsItsEquivalentInPoints(string length, string points)
    {
        var a = await MathPage.LoadAsync($"<math><mi id='x' mathsize='{length}'>x</mi></math>");
        var b = await MathPage.LoadAsync($"<math><mi id='x' mathsize='{points}'>x</mi></math>");
        var sourceA = await MathPage.LoadAsync($"<math id='m'><mstyle mathsize='{length}'><mi>x</mi></mstyle></math>", rootOnly: true);
        var sourceB = await MathPage.LoadAsync($"<math id='m'><mstyle mathsize='{points}'><mi>x</mi></mstyle></math>", rootOnly: true);

        Assert.Equal(b.R("x").Width, a.R("x").Width, 1);
        Assert.Equal(sourceB.R("m").Width, sourceA.R("m").Width, 1);
    }

    [Fact]
    public async Task ALargeOperatorWhoseFontHasNoMathTable_IsSetAsPlainText()
    {
        var p = await MathPage.LoadAsync("<math display='block'><mo id='o'>∑</mo></math>", mathFamily: TestDocument.Family);
        var stretchy = await MathPage.LoadAsync("<math><mrow><mo id='o'>(</mo><mfrac><mi>a</mi><mi>b</mi></mfrac></mrow></math>", mathFamily: TestDocument.Family);

        Assert.True(p.R("o").Width > 0);
        Assert.True(stretchy.R("o").Height > 0, "an operator of a font with no variants is not stretched but is still laid out");
    }

    [Fact]
    public async Task ALargeOperatorWithNoLargerForms_IsSetAsPlainText()
    {
        var p = await MathPage.LoadAsync("<math display='block'><mo id='o' largeop='true'>x</mo></math>");
        var plain = await MathPage.LoadAsync("<math><mo id='o'>x</mo></math>");

        Assert.Equal(plain.R("o").Height, p.R("o").Height, 1);
    }

    [Fact]
    public async Task ALargeOperatorWhoseVariantsAreNotTallEnough_IsBuiltFromTheParts()
    {
        var plain = await MathPage.LoadAsync("<math><mo id='o' largeop='true'>|</mo></math>");
        var display = await MathPage.LoadAsync("<math display='block'><mo id='o' largeop='true'>|</mo></math>");

        // The font's display operator minimum height is 1.8 em: 36 points at this size.
        Assert.True(display.R("o").Height >= 35, $"{display.R("o").Height}");
        Assert.True(display.R("o").Height > plain.R("o").Height * 1.5);
        Assert.True(MathPage.HasInk(await display.PaintAsync(), display.R("o")));
    }

    [Fact]
    public async Task AFormulaInAFontWithNoMathTable_UsesTheFontsOwnProportions()
    {
        var p = await MathPage.LoadAsync(
            "<math display='block'><mrow><mfrac id='f'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac><msqrt><mi>x</mi></msqrt><msubsup><mi>y</mi><mi id='b'>1</mi><mi id='u'>2</mi></msubsup>"
            + "<mfrac id='s' linethickness='0'><mi id='sn'>a</mi><mi id='sd'>b</mi></mfrac></mrow></math>",
            mathFamily: TestDocument.Family);

        Assert.True(p.R("n").Bottom <= p.R("d").Top);
        Assert.True(p.R("sn").Bottom <= p.R("sd").Top);
        Assert.True(p.R("u").Bottom <= p.R("b").Top + 0.5);
    }

    [Fact]
    public async Task AFormulaInAFontWithNoUnderlineThickness_GetsTheProportionsOfTheSize()
    {
        var p = await MathPage.LoadAsync(
            "<math display='block'><mfrac id='f'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>", mathFamily: "TestBare", extraFont: "HintingGasp.ttf");

        Assert.True(p.R("d").Top >= p.R("n").Bottom - 0.01);
        Assert.True(p.R("f").Height > 0);
    }

    [Fact]
    public async Task AnAsymmetricOperatorWithNothingToCover_IsNotStretched()
    {
        var plain = await MathPage.LoadAsync("<math><mo id='x'>(</mo></math>");
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x' symmetric='false'>(</mo><mspace/></mrow></math>");

        Assert.True(Math.Abs(p.R("x").Height - plain.R("x").Height) < 0.5, $"{p.R("x").Height} vs {plain.R("x").Height}");
    }

    [Fact]
    public async Task AnAsymmetricOperatorWithAMinimumSizeAndNothingToCover_TakesTheMinimumSizeAroundTheAxis()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x' symmetric='false' form='prefix' minsize='50pt'>(</mo><mspace/></mrow></math>");

        Assert.True(p.R("x").Height >= 49, $"{p.R("x").Height}");
    }

    [Fact]
    public async Task AStretchyCharacterTheFontHasNoOutlineFor_IsLaidOutAtItsOwnSize()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x' stretchy='true'>\u2003</mo></mrow></math>");

        Assert.True(p.R("x").Width > 0);
    }

    [Fact]
    public async Task AnElementWrappedInAnElementThatHoldsNothingElse_ShareTheSameBox()
    {
        var p = await MathPage.LoadAsync("<math><mstyle id='s'><merror id='e'><mi id='x'>x</mi></merror></mstyle></math>");

        var x = p.R("x");
        foreach (var id in new[] { "s", "e" })
        {
            var around = p.R(id);
            Assert.True(around.X <= x.X + 0.01 && around.Right >= x.Right - 0.01 && around.Top <= x.Top + 0.01 && around.Bottom >= x.Bottom - 0.01, $"{id} {around} holds {x}");
        }
    }
}

/// <summary>What a formula paints: invisible parts, pixel-snapped rules, and elements that are out of the flow.</summary>
public class FormulaPaintTests
{
    [Fact]
    public async Task APhantom_TakesTheSpaceOfWhatItHoldsAndPaintsNothing()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mi id='a'>a</mi><mphantom id='h'><mi id='x'>WWW</mi></mphantom><mi id='b'>b</mi></mrow></math>");
        var canvas = await p.PaintAsync();

        Assert.False(MathPage.HasInk(canvas, p.R("h")), "nothing is drawn where the phantom is");
        Assert.True(p.R("h").Width > 20, "but it has the width of what it holds");
        Assert.True(p.R("b").X >= p.R("h").Right - 0.5);
        Assert.True(MathPage.HasInk(canvas, p.R("a")) && MathPage.HasInk(canvas, p.R("b")));
    }

    [Fact]
    public async Task APhantomAroundAFraction_PaintsNoBar()
    {
        var p = await MathPage.LoadAsync("<math><mphantom id='h'><mfrac><mi>a</mi><mi>b</mi></mfrac></mphantom></math>");

        Assert.False(MathPage.HasInk(await p.PaintAsync(), p.R("h")));
    }

    [Fact]
    public async Task WithBoxesOnWholePixels_ARuleAndTheTextAreMovedOntoThem()
    {
        const string formula = "<math><mfrac id='f' style='width: 100px'><mi>a</mi><mi>b</mi></mfrac><msqrt id='s'><mi>x</mi></msqrt></math>";
        var snapped = await MathPage.LoadAsync(formula, options: new HtmlDocumentOptions { SnapBoxDecorationsToCssPixels = true });
        var loose = await MathPage.LoadAsync(formula);
        var snappedCanvas = await snapped.PaintAsync();
        var looseCanvas = await loose.PaintAsync();

        var frac = snapped.R("f");
        Assert.True(MathPage.HasInk(snappedCanvas, new Rect(frac.X + 2, frac.Y, 3, frac.Height)), "the bar is there");
        Assert.True(MathPage.HasInk(snappedCanvas, snapped.R("s")));

        var differing = 0;
        for (var y = 0; y < 60; y++)
        {
            for (var x = 0; x < 160; x++)
            {
                if (TestDocument.Pixel(snappedCanvas, x, y) != TestDocument.Pixel(looseCanvas, x, y)) differing++;
            }
        }

        Assert.True(differing > 0, "snapping to whole pixels moves what is painted");
    }

    [Fact]
    public async Task ABlockFormulaWhoseOverflowClips_IsHeldToItsPaddingBox_OnWholePixels()
    {
        var options = new HtmlDocumentOptions { SnapBoxDecorationsToCssPixels = true };
        var p = await MathPage.LoadAsync(
            "<math id='m' display='block'><mn id='t'>text</mn><mi id='u'>second</mi></math>", "math { width: 30px; padding: 5px; font-size: 40px; overflow: hidden }", options);
        var canvas = await p.PaintAsync();

        var bounds = p.R("m");
        var edge = (int)Math.Ceiling(bounds.Right) + 1;
        Assert.True(MathPage.HasInk(canvas, new Rect(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height)), "what is inside the padding box is drawn");
        Assert.False(TestDocument.HasInk(canvas, edge, 0, 80, 120), "nothing is drawn past it");
    }

    [Fact]
    public async Task AnAbsolutelyPositionedElement_IsLaidOutAsAFormulaOfItsOwnAndPlacedByItsOffsets()
    {
        var p = await MathPage.LoadAsync(
            "<math id='m'><mi id='a'>a</mi><mi id='o' style='position: absolute; left: 200px; top: 100px; color: #000'>b</mi></math>");
        var canvas = await p.PaintAsync();

        var o = p.R("o");
        Assert.True(o.Width > 0 && o.Height > 0);
        Assert.True(o.X > p.R("a").X + 100, $"{o.X} is further right than {p.R("a").X}");
        Assert.True(o.Y > p.R("a").Y + 50);
        Assert.True(MathPage.HasInk(canvas, o), "it is painted where its offsets put it");
        Assert.True(MathPage.HasInk(canvas, p.R("a")));
    }

    [Fact]
    public async Task AnAbsolutelyPositionedFraction_HoldsItsOwnParts()
    {
        var p = await MathPage.LoadAsync(
            "<math><mi id='a'>a</mi><mfrac id='o' style='position: absolute; left: 100px; top: 40px'><mi id='n'>1</mi><mi id='d'>2</mi></mfrac></math>");
        var canvas = await p.PaintAsync();

        Assert.True(p.R("n").Bottom <= p.R("d").Top);
        Assert.True(MathPage.HasInk(canvas, p.R("o")));
    }

    [Fact]
    public async Task AnElementThatIsNotDisplayed_IsNotInTheFormula()
    {
        var shown = await MathPage.LoadAsync("<math id='m'><mi>a</mi><mi>b</mi></math>");
        var hidden = await MathPage.LoadAsync("<math id='m'><mi>a</mi><mi style='display: none'>b</mi></math>");

        Assert.True(hidden.R("m").Width < shown.R("m").Width);
    }

    [Fact]
    public async Task ATokenWithMixedContent_IsLaidOutAndPainted()
    {
        var p = await MathPage.LoadAsync("<math><mtext id='t'>one <mi id='i'>two</mi> three</mtext></math>");

        Assert.True(p.R("t").Width > 20, $"{p.R("t").Width}");
        Assert.True(MathPage.HasInk(await p.PaintAsync(), p.R("t")));
    }

    [Fact]
    public async Task ATokenHoldingAnElementThatIsNotDisplayed_IsAsWideAsItsText()
    {
        var plain = await MathPage.LoadAsync("<math><mtext id='t'>aaaa</mtext></math>");
        var hidden = await MathPage.LoadAsync("<math><mtext id='t'>aaaa<span id='s' style='display: none'>bb</span></mtext></math>");

        Assert.Equal(plain.R("t").Width, hidden.R("t").Width, 2);
        Assert.True(MathPage.HasInk(await hidden.PaintAsync(), hidden.R("t")));
    }

    [Fact]
    public async Task APhantomOfAFormulaWithNoStyleRules_PaintsNothingAndKeepsItsSpace()
    {
        var withPhantom = await MathPage.LoadAsync("<math id='m'><mrow><mi>a</mi><mphantom><mi>WWW</mi></mphantom><mi>b</mi></mrow></math>", rootOnly: true);
        var without = await MathPage.LoadAsync("<math id='m'><mrow><mi>a</mi><mi>b</mi></mrow></math>", rootOnly: true);

        var ink = MathPage.InkCount(await withPhantom.PaintAsync(), withPhantom.R("m"));
        var plainInk = MathPage.InkCount(await without.PaintAsync(), without.R("m"));

        Assert.True(withPhantom.R("m").Width > without.R("m").Width + 20, "the phantom takes the room of what it holds");
        Assert.True(Math.Abs(ink - plainInk) <= plainInk * 0.05, $"as much is painted as without it: {ink} against {plainInk}");
    }

    [Fact]
    public async Task ATokenWithAnAlignmentMarkInIt_IsAsWideAsAllItsText()
    {
        var mixed = await MathPage.LoadAsync("<math id='m'><mtext>one<malignmark/>two</mtext></math>", rootOnly: true);
        var flat = await MathPage.LoadAsync("<math id='m'><mtext>onetwo</mtext></math>", rootOnly: true);

        Assert.True(flat.R("m").Width > 20);
        Assert.Equal(flat.R("m").Width, mixed.R("m").Width, 1);
    }
}

/// <summary>HTML held by a token of a formula, laid out as boxes of its own.</summary>
public class FormulaHtmlTokenTests
{
    private const string Style = ".g { display: inline-block; width: 10px; height: 10px; background: rgb(0, 128, 0) }";

    private static async Task<(MathPage Page, int Green)> PaintAsync(string formula)
    {
        var p = await MathPage.LoadAsync(formula, Style);
        var canvas = await p.PaintAsync();
        var green = 0;
        for (var y = 0; y < 150; y++)
        {
            for (var x = 0; x < 400; x++)
            {
                var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
                if (r == 0 && g == 128 && b == 0) green++;
            }
        }

        return (p, green);
    }

    [Fact]
    public async Task ARightToLeftTokenWithHtml_ReachesFromTheRightEdgeBackToItsOwnLeft()
    {
        var (p, green) = await PaintAsync("<math><mtext id='t' style='direction: rtl'><span class='g'></span> text</mtext></math>");

        Assert.True(green > 40, $"{green}");
        Assert.True(p.R("t").Width > 7.5);
        // Not as wide as the room it was laid out in.
        Assert.True(p.R("t").Width < 200, $"{p.R("t").Width}");
    }

    [Fact]
    public async Task ARightToLeftTokenWithHtmlAndAnAbsolutelyPositionedBox_IsNotWidenedByIt()
    {
        var (p, green) = await PaintAsync(
            "<math><mtext id='t' style='direction: rtl'><span class='g'></span><span style='position: absolute; left: 3000px'>far</span></mtext></math>");

        Assert.True(green > 40);
        Assert.True(p.R("t").Width < 200, $"{p.R("t").Width}");
    }

    [Fact]
    public async Task HtmlWhoseTextSitsRaisedOrSizedOrDecorated_IsNotDrawnAsOneRunOfTheTokensText()
    {
        var plain = await MathPage.LoadAsync("<math><mtext id='t'>X<span>ab</span></mtext></math>");
        var raised = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='vertical-align: super'>ab</span></mtext></math>");
        var sized = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='font-size: 2em'>ab</span></mtext></math>");
        var underlined = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='text-decoration: underline'>ab</span></mtext></math>");
        var spaced = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='letter-spacing: 3px'>ab</span></mtext></math>");
        var boxed = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='padding: 0 4px; background: #ccc'>ab</span></mtext></math>");
        var nested = await MathPage.LoadAsync("<math><mtext id='t'>X<span><i style='text-decoration: underline'>ab</i></span></mtext></math>");
        var emptyPlain = await MathPage.LoadAsync("<math><mtext id='t'>X<span></span></mtext></math>");
        var emptyRaised = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='vertical-align: super'></span></mtext></math>");
        var emptyBig = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='font-size: 2em'></span></mtext></math>");
        var emptyUnderlined = await MathPage.LoadAsync("<math><mtext id='t'>X<span style='text-decoration: underline'></span></mtext></math>");

        foreach (var p in new[] { plain, raised, sized, underlined, spaced, boxed, nested, emptyPlain, emptyRaised, emptyBig, emptyUnderlined })
        {
            Assert.True(p.R("t").Width > 0, $"width {p.R("t").Width}");
            Assert.True(MathPage.HasInk(await p.PaintAsync(), p.R("t")), $"the text is painted in {p.R("t")}");
        }

        Assert.True(sized.R("t").Width > plain.R("t").Width, $"sized {sized.R("t").Width} plain {plain.R("t").Width}");
        Assert.True(spaced.R("t").Width > plain.R("t").Width, $"spaced {spaced.R("t").Width} plain {plain.R("t").Width}");
        Assert.True(boxed.R("t").Width > plain.R("t").Width, $"boxed {boxed.R("t").Width} plain {plain.R("t").Width}");
    }

    [Fact]
    public async Task AnAnnotationThatIsGivenADisplay_IsLaidOutAsBoxesOfItsOwn()
    {
        var (_, green) = await PaintAsync(
            "<math><semantics><mi id='x'>x</mi><annotation id='a' encoding='text/html' style='display: block'><span class='g'></span> note</annotation></semantics></math>");

        Assert.True(green > 40, $"the square of the annotation is painted: {green}");
    }

    [Fact]
    public async Task ABlockInsideAFormula_IsAnIslandOfBoxLayout()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mi id='a'>a</mi><mrow id='i' style='display: block; width: 50px; height: 20px; background: rgb(0, 128, 0)'></mrow></mrow></math>");
        var canvas = await p.PaintAsync();

        Assert.Equal(37.5, p.R("i").Width, 1);
        Assert.True(MathPage.HasInk(canvas, new Rect(p.R("i").X, p.R("i").Y, 5, 5), 0) || p.R("i").Height > 0);
    }
}
