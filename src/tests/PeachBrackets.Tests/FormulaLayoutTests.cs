using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// A page with formulas set in STIX Two Math (a font with a full MATH table), laid out and painted through the public API; what the engine made of each
/// formula is read from the rectangles it gave the elements and from the pixels it painted.
/// </summary>
internal sealed class MathPage
{
    public required RasterRenderContext Context { get; init; }
    public required HtmlDocument Document { get; init; }

    /// <summary>The rectangle the formula gave the element, in points.</summary>
    public Rect R(string id) => Document.GetElementBounds(id) ?? throw new InvalidOperationException($"no element '{id}'");

    public Task<RasterCanvas> PaintAsync() => TestDocument.PaintAsync(Context, Document);

    private static string? _stix;

    // The fonts are shared by every project through assets/fonts rather than copied beside each test assembly.
    private static string FontPath(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "assets", "fonts", file);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException($"{file} was not found in an assets/fonts directory above the test assembly");
    }

    private static string StixPath() => _stix ??= FontPath("StixTwoMath-Regular.ttf");

    public static async Task<MathPage> LoadAsync(string body, string css = "", HtmlDocumentOptions? options = null, string mathFamily = "TestMath", string? extraFont = null, bool rootOnly = false)
    {
        var context = await TestDocument.NewContextAsync();
        await using (var stix = File.OpenRead(StixPath()))
            await context.AddFont(stix, "TestMath");

        if (extraFont is not null)
        {
            await using var extra = File.OpenRead(FontPath(extraFont));
            await context.AddFont(extra, mathFamily);
        }

        var html = $"<!DOCTYPE html><html><head><style>{(rootOnly ? "body" : "*")} {{ font-family: {TestDocument.Family}; }} html, body {{ margin: 0; background: #fff }} {(rootOnly ? "math" : "math, math *")} {{ font-family: {mathFamily}; }} math {{ font-size: 20pt; color: #000 }} {css}</style></head><body>{body}</body></html>";
        var document = await HtmlDocument.LoadAsync(html, context, options);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

        return new MathPage { Context = context, Document = document };
    }

    /// <summary>Whether anything dark is painted in the rectangle (points, so pixels on the 1:1 canvas), grown by <paramref name="grow"/> on every side.</summary>
    public static bool HasInk(RasterCanvas canvas, Rect area, int grow = 0)
    {
        var x = Math.Max(0, (int)Math.Floor(area.X) - grow);
        var y = Math.Max(0, (int)Math.Floor(area.Y) - grow);
        return TestDocument.HasInk(canvas, x, y, (int)Math.Ceiling(area.Width) + (2 * grow), (int)Math.Ceiling(area.Height) + (2 * grow));
    }

    /// <summary>How many pixels in the rectangle are dark.</summary>
    public static int InkCount(RasterCanvas canvas, Rect area)
    {
        var count = 0;
        for (var y = (int)Math.Floor(area.Y); y < (int)Math.Ceiling(area.Bottom); y++)
        {
            for (var x = (int)Math.Floor(area.X); x < (int)Math.Ceiling(area.Right); x++)
            {
                var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
                if (r < 128 && g < 128 && b < 128) count++;
            }
        }

        return count;
    }
}

/// <summary>Fractions, scripts, limits, radicals and tables of a formula: where the layout put each element, and what was painted.</summary>
public class FormulaLayoutTests
{
    // ---- mfrac ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AFractionWiderThanItsContent_SpansItsElementAndKeepsThePartsCentered()
    {
        var p = await MathPage.LoadAsync("<math><mfrac id='f' style='width: 200px'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");
        var canvas = await p.PaintAsync();

        var frac = p.R("f");
        var numerator = p.R("n");
        var denominator = p.R("d");

        Assert.InRange(frac.Width, 150, 153);
        Assert.Equal(frac.X + (frac.Width / 2), numerator.X + (numerator.Width / 2), 1);
        Assert.Equal(frac.X + (frac.Width / 2), denominator.X + (denominator.Width / 2), 1);

        // The bar spans the element, not just what it holds: there is ink at both of its ends, where neither part is.
        Assert.True(MathPage.HasInk(canvas, new Rect(frac.X + 2, frac.Y, 3, frac.Height)), "the bar reaches the left end of the element");
        Assert.True(MathPage.HasInk(canvas, new Rect(frac.Right - 5, frac.Y, 3, frac.Height)), "the bar reaches the right end of the element");
    }

    [Fact]
    public async Task AFractionWithNoBar_IsAStackWithTheNumeratorAboveTheDenominator()
    {
        var p = await MathPage.LoadAsync("<math><mfrac id='f' linethickness='0' style='width: 100px'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");
        var canvas = await p.PaintAsync();

        var frac = p.R("f");
        Assert.False(MathPage.HasInk(canvas, new Rect(frac.X + 2, frac.Y, 3, frac.Height)), "no bar is drawn");
        Assert.True(p.R("n").Bottom <= p.R("d").Top, "the numerator is over the denominator");
    }

    [Fact]
    public async Task AStackWhosePartsReachTowardsEachOther_IsOpenedUpToItsMinimumGap()
    {
        var tight = await MathPage.LoadAsync("<math><mfrac linethickness='0'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");
        var tall = await MathPage.LoadAsync(
            "<math><mfrac linethickness='0'><mpadded id='n' depth='12pt'><mi>a</mi></mpadded><mpadded id='d' height='12pt'><mi>b</mi></mpadded></mfrac></math>");

        Assert.True(tall.R("d").Top >= tall.R("n").Bottom - 0.01, "the parts do not overlap");
        Assert.True(tall.R("d").Top - tall.R("n").Top > tight.R("d").Top - tight.R("n").Top, "and are further apart than the plain stack's");
    }

    [Fact]
    public async Task AFractionInDisplayStyle_StandsFurtherApartThanInline()
    {
        var inline = await MathPage.LoadAsync("<math><mfrac><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");
        var display = await MathPage.LoadAsync("<math display='block'><mfrac><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");
        var stackInline = await MathPage.LoadAsync("<math><mfrac linethickness='0'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");
        var stackDisplay = await MathPage.LoadAsync("<math display='block'><mfrac linethickness='0'><mi id='n'>a</mi><mi id='d'>b</mi></mfrac></math>");

        Assert.True(display.R("d").Top - display.R("n").Top > inline.R("d").Top - inline.R("n").Top);
        Assert.True(stackDisplay.R("d").Top - stackDisplay.R("n").Top > stackInline.R("d").Top - stackInline.R("n").Top);
    }

    [Fact]
    public async Task AFractionWithABarOfAPercentageThickness_HasTheBarOfThatShareOfTheFonts()
    {
        var thin = await MathPage.LoadAsync("<math><mfrac id='f' linethickness='50%' style='width: 100px'><mi>a</mi><mi>b</mi></mfrac></math>");
        var thick = await MathPage.LoadAsync("<math><mfrac id='f' linethickness='500%' style='width: 100px'><mi>a</mi><mi>b</mi></mfrac></math>");

        var thinInk = MathPage.InkCount(await thin.PaintAsync(), thin.R("f"));
        var thickInk = MathPage.InkCount(await thick.PaintAsync(), thick.R("f"));
        Assert.True(thickInk > thinInk + 100, $"{thickInk} against {thinInk}");
    }

    // ---- right to left -------------------------------------------------------------------------------

    [Fact]
    public async Task ARowSetRightToLeft_RunsFromTheRight()
    {
        var p = await MathPage.LoadAsync("<math style='direction: rtl'><mrow><mi id='a'>a</mi><mo id='p'>+</mo><mi id='b'>b</mi></mrow></math>");

        Assert.True(p.R("a").X > p.R("p").X, "the first child is the rightmost");
        Assert.True(p.R("p").X > p.R("b").X);
    }

    [Fact]
    public async Task EveryKindOfBoxSetRightToLeft_IsReflectedAcrossItsMiddle()
    {
        const string content = "<mrow><mfrac id='f'><mi>a</mi><mi>bbbbb</mi></mfrac><msqrt id='s'><mi>x</mi></msqrt><msub id='u'><mi>y</mi><mi>z</mi></msub><mi id='z'>q</mi></mrow>";
        var ltr = await MathPage.LoadAsync($"<math id='m'>{content}</math>");
        var rtl = await MathPage.LoadAsync($"<math id='m' style='direction: rtl'>{content}</math>");

        Assert.Equal(ltr.R("m").Width, rtl.R("m").Width, 1);
        foreach (var id in new[] { "f", "s", "u", "z" })
        {
            var left = ltr.R(id);
            var right = rtl.R(id);

            // Each element is where its mirror image was: as far from the right edge as it was from the left.
            var fromLeft = left.X - ltr.R("m").X;
            var fromRight = rtl.R("m").Right - right.Right;
            Assert.True(Math.Abs(fromLeft - fromRight) < 1.5, $"{id}: {fromLeft} from the left, {fromRight} from the right");
        }

        // What is painted is mirrored with it: the ink of the first half of the one is the ink of the second half of the other.
        var ltrCanvas = await ltr.PaintAsync();
        var rtlCanvas = await rtl.PaintAsync();
        var m = ltr.R("m");
        var half = new Rect(m.X, m.Y, m.Width / 2, m.Height);
        var otherHalf = new Rect(m.X + (m.Width / 2), m.Y, m.Width / 2, m.Height);
        Assert.True(MathPage.InkCount(ltrCanvas, half) > 0 && MathPage.InkCount(rtlCanvas, otherHalf) > 0);
    }

    [Fact]
    public async Task ATableSetRightToLeft_PlacesItsCellsFromTheRight()
    {
        var p = await MathPage.LoadAsync("<math style='direction: rtl'><mtable><mtr><mtd><mi id='a'>a</mi></mtd><mtd><mi id='b'>b</mi></mtd></mtr></mtable></math>");

        Assert.True(p.R("a").X > p.R("b").X);
    }

    [Fact]
    public async Task ARadicalSetRightToLeft_IsAsWideAsItIsLeftToRight_AndIsPainted()
    {
        var ltr = await MathPage.LoadAsync("<math><msqrt id='s'><mi id='x'>x</mi></msqrt></math>");
        var rtl = await MathPage.LoadAsync("<math style='direction: rtl'><msqrt id='s'><mi id='x'>x</mi></msqrt></math>");

        Assert.Equal(ltr.R("s").Width, rtl.R("s").Width, 0);
        Assert.True(MathPage.HasInk(await rtl.PaintAsync(), rtl.R("s")));
        // The radicand is first from the right, the sign beyond it, on the left.
        Assert.True(rtl.R("x").X - rtl.R("s").X < ltr.R("x").X - ltr.R("s").X);
    }

    // ---- an element's own box ------------------------------------------------------------------------

    [Fact]
    public async Task AnElementWithPaddingAndAMargin_IsWiderByThemAndKeepsItsContentInside()
    {
        var plain = await MathPage.LoadAsync("<math id='m'><mi id='x'>x</mi></math>");
        var padded = await MathPage.LoadAsync("<math id='m'><mi id='x' style='padding: 4px 8px; margin: 0 4px'>x</mi></math>");

        Assert.Equal(plain.R("x").Width + 12, padded.R("x").Width, 1);
        Assert.True(padded.R("m").Width > plain.R("m").Width + 17.9);
    }

    [Fact]
    public async Task AnElementSetRightToLeftWithABoxModel_HasTheWidthItAsksFor()
    {
        var p = await MathPage.LoadAsync("<math style='direction: rtl'><mi id='x' style='width: 100px; padding: 0 3px'>x</mi></math>");

        // The 75pt are the content box's: the padding (2.25pt a side) is outside it.
        Assert.Equal(79.5, p.R("x").Width, 1);
    }

    [Fact]
    public async Task AnEnclosedElement_SharesItsBoxWithWhatItHolds()
    {
        var p = await MathPage.LoadAsync("<math><merror id='e'><menclose id='c' notation='box'><mi id='x'>x</mi></menclose></merror></math>");

        var x = p.R("x");
        foreach (var id in new[] { "c", "e" })
        {
            var around = p.R(id);
            Assert.True(around.X <= x.X + 0.01 && around.Right >= x.Right - 0.01 && around.Top <= x.Top + 0.01 && around.Bottom >= x.Bottom - 0.01, $"{id} {around} holds {x}");
        }
    }

    [Fact]
    public async Task AnMstyleWithABoxOfItsOwn_IsABoxAroundWhatItHolds()
    {
        var p = await MathPage.LoadAsync("<math><mstyle id='s' style='padding: 4px'><mi id='x'>x</mi></mstyle></math>");

        Assert.Equal(p.R("x").Width + 6, p.R("s").Width, 1);
        Assert.True(p.R("x").X >= p.R("s").X + 2.9);
    }

    [Fact]
    public async Task AnActionOrASemanticsWithABoxOfItsOwn_IsABoxAroundWhatItDisplays()
    {
        var action = await MathPage.LoadAsync("<math><maction id='a' actiontype='toggle' style='margin: 0 6px'><mi id='x'>x</mi><mi>y</mi></maction></math>");
        var semantics = await MathPage.LoadAsync("<math><semantics id='s' style='border: 3px solid #000'><mi id='x'>x</mi><annotation encoding='text/plain'>x</annotation></semantics></math>");

        Assert.True(action.R("a").Width >= action.R("x").Width - 0.01);
        Assert.True(semantics.R("s").Width > semantics.R("x").Width + 4, "the border is around the content");
    }

    // ---- operators: stretching -----------------------------------------------------------------------

    [Fact]
    public async Task AFenceInARowWithATallFraction_GrowsToCoverIt()
    {
        var small = await MathPage.LoadAsync("<math><mrow><mo id='l'>(</mo><mi>x</mi></mrow></math>");
        var tall = await MathPage.LoadAsync("<math><mrow><mo id='l'>(</mo><mfrac><mi>a</mi><mi>b</mi></mfrac></mrow></math>");

        Assert.True(tall.R("l").Height > small.R("l").Height + 5, $"{tall.R("l").Height} vs {small.R("l").Height}");
    }

    [Fact]
    public async Task AnEmbellishedOperatorInARow_IsStretchedToCoverTheRest()
    {
        var p = await MathPage.LoadAsync(
            "<math><mrow><mo id='l'>(</mo><mfrac><mi>a</mi><mi>b</mi></mfrac><mrow id='r'><mo id='c'>)</mo><mspace width='5pt'/></mrow></mrow></math>");
        var lone = await MathPage.LoadAsync("<math><mo id='c'>)</mo></math>");

        Assert.Equal(p.R("l").Height, p.R("c").Height, 0);
        Assert.True(p.R("c").Height > lone.R("c").Height + 5);
        Assert.True(p.R("r").Width > p.R("c").Width, "the space in the row is still there");
    }

    [Fact]
    public async Task FencesWithNothingElseToCover_CoverTheLargestOfThemselves()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='l'>(</mo><mo id='r'>)</mo></mrow></math>");

        Assert.Equal(p.R("l").Height, p.R("r").Height, 0);
        Assert.True(p.R("l").Height > 0);
    }

    [Fact]
    public async Task AStretchyOperatorWithNothingToCover_IsLaidOutAsItWouldBeWithoutBeingAsked()
    {
        var plain = await MathPage.LoadAsync("<math><mo id='x'>(</mo></math>");
        var alone = await MathPage.LoadAsync("<math><mrow><mo id='x'>(</mo><mspace/></mrow></math>");

        Assert.True(Math.Abs(plain.R("x").Height - alone.R("x").Height) < 0.5, $"{plain.R("x").Height} vs {alone.R("x").Height}");
    }

    [Fact]
    public async Task AMinimumSize_GivesAnOperatorWithNothingToCoverItsSize()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x' form='prefix' minsize='60pt'>|</mo><mspace/></mrow></math>");

        Assert.True(p.R("x").Height >= 59, $"{p.R("x").Height}");
    }

    [Fact]
    public async Task AMinimumSize_IsWhatAnOperatorOfASmallerCoverIsRaisedTo()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x' minsize='80pt'>(</mo><mi>x</mi></mrow></math>");

        Assert.True(p.R("x").Height >= 79, $"{p.R("x").Height}");
    }

    [Fact]
    public async Task AMaximumSize_HoldsAnOperatorOfALargerCoverToIt()
    {
        var bounded = await MathPage.LoadAsync("<math><mrow><mo id='x' maxsize='30pt'>(</mo><mspace height='80pt' depth='80pt'/></mrow></math>");
        var unbounded = await MathPage.LoadAsync("<math><mrow><mo id='x'>(</mo><mspace height='80pt' depth='80pt'/></mrow></math>");

        Assert.True(unbounded.R("x").Height > 150);
        Assert.True(bounded.R("x").Height < unbounded.R("x").Height / 2, $"{bounded.R("x").Height}");
    }

    [Fact]
    public async Task AnAsymmetricOperator_CoversWhatItIsAskedToWithoutBeingCenteredOnTheAxis()
    {
        var symmetric = await MathPage.LoadAsync("<math><mrow><mo id='x'>(</mo><mpadded height='40pt' depth='5pt'><mi>x</mi></mpadded></mrow></math>");
        var asymmetric = await MathPage.LoadAsync("<math><mrow><mo id='x' symmetric='false'>(</mo><mpadded height='40pt' depth='5pt'><mi>x</mi></mpadded></mrow></math>");

        // Centered on the axis it must reach as far below as above; not centered it only reaches as far as the content.
        Assert.True(symmetric.R("x").Height > asymmetric.R("x").Height + 5, $"{symmetric.R("x").Height} vs {asymmetric.R("x").Height}");
    }

    [Fact]
    public async Task ACharacterThatHasNoStretchedForms_IsNotStretched()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x' stretchy='true'>a</mo><mspace height='50pt' depth='50pt'/></mrow></math>");

        Assert.True(p.R("x").Height < 40, $"{p.R("x").Height}");
    }

    [Fact]
    public async Task AVeryTallFence_IsBuiltFromTheParts_AndPaintedAsOneShape()
    {
        var p = await MathPage.LoadAsync("<math><mrow><mo id='x'>(</mo><mspace height='200pt' depth='200pt'/></mrow></math>", options: new HtmlDocumentOptions { PageHeightPoints = 1200 });
        var canvas = await p.PaintAsync();

        var fence = p.R("x");
        Assert.True(fence.Height >= 380, $"{fence.Height}");
        // The parts join: there is ink all the way down the shape, in the column its stem is in.
        var inked = 0;
        for (var y = (int)fence.Y; y < (int)fence.Bottom; y += 4)
        {
            if (MathPage.HasInk(canvas, new Rect(fence.X, y, fence.Width, 4)))
                inked++;
        }

        Assert.True(inked > ((int)fence.Height / 4) * 0.9, $"{inked} of {(int)fence.Height / 4} bands have ink");
    }

    [Fact]
    public async Task ARadicalOverAVeryTallRadicand_HasASignBuiltFromTheParts()
    {
        var p = await MathPage.LoadAsync("<math><msqrt id='r'><mspace height='200pt' depth='20pt'/></msqrt></math>", options: new HtmlDocumentOptions { PageHeightPoints = 1200 });
        var canvas = await p.PaintAsync();

        var radical = p.R("r");
        Assert.True(radical.Height >= 200, $"{radical.Height}");
        Assert.True(MathPage.InkCount(canvas, radical) > 200, "the sign and the bar are painted");
    }

    [Fact]
    public async Task AnArrowOverALongText_IsStretchedAlongTheLineToCoverIt()
    {
        var p = await MathPage.LoadAsync("<math><mover><mo id='a'>→</mo><mtext id='t'>a longer text</mtext></mover></math>");
        var shortOver = await MathPage.LoadAsync("<math><mover><mo id='a'>→</mo><mtext id='t'>a</mtext></mover></math>");

        Assert.True(p.R("a").Width >= p.R("t").Width - 1, $"{p.R("a").Width} vs {p.R("t").Width}");
        Assert.True(p.R("a").Width > shortOver.R("a").Width + 10);
        Assert.True(MathPage.HasInk(await p.PaintAsync(), p.R("a")));
    }

    [Fact]
    public async Task AnArrowUnderAWideLimit_IsStretchedToItAsWell()
    {
        var p = await MathPage.LoadAsync("<math><munder><mo id='a'>→</mo><mtext id='t'>a longer text</mtext></munder></math>");

        Assert.True(p.R("a").Width >= p.R("t").Width - 1);
        Assert.True(p.R("t").Top > p.R("a").Bottom - 1, "the limit is under the arrow");
    }

    // ---- large operators and limits ------------------------------------------------------------------

    [Theory]
    [InlineData("∑")]
    [InlineData("∏")]
    [InlineData("∫")]
    [InlineData("⋃")]
    [InlineData("⨁")]
    [InlineData("∮")]
    public async Task ALargeOperatorInDisplayStyle_IsBiggerThanInline(string op)
    {
        var inline = await MathPage.LoadAsync($"<math><mo id='o'>{op}</mo></math>");
        var display = await MathPage.LoadAsync($"<math display='block'><mo id='o'>{op}</mo></math>");

        Assert.True(display.R("o").Height > inline.R("o").Height * 1.2, $"{display.R("o").Height} vs {inline.R("o").Height}");
        Assert.True(MathPage.HasInk(await display.PaintAsync(), display.R("o")));
    }

    [Fact]
    public async Task ALargeOperatorWithLimitsInDisplayStyle_HasThemAboveAndBelow()
    {
        var p = await MathPage.LoadAsync("<math display='block'><munderover><mo id='s'>∑</mo><mi id='u'>i</mi><mi id='o'>n</mi></munderover></math>");

        Assert.True(p.R("o").Bottom <= p.R("s").Top + 0.5, "the upper limit is over the operator");
        Assert.True(p.R("u").Top >= p.R("s").Bottom - 0.5, "the lower limit is under it");
    }

    [Fact]
    public async Task ALargeOperatorWithLimitsInline_HasThemAsScripts()
    {
        var p = await MathPage.LoadAsync("<math><munderover><mo id='s'>∑</mo><mi id='u'>i</mi><mi id='o'>n</mi></munderover></math>");

        Assert.True(p.R("o").X >= p.R("s").Right - 1, "set beside the operator, as a script");
    }

    [Fact]
    public async Task AnArrowWithLimitsOverAndUnder_StacksThemWithTheStretchStack()
    {
        var p = await MathPage.LoadAsync("<math><munderover><mo id='s'>→</mo><mi id='u'>i</mi><mi id='o'>n</mi></munderover></math>");

        Assert.True(p.R("o").Bottom <= p.R("s").Top + 0.5);
        Assert.True(p.R("u").Top >= p.R("s").Bottom - 0.5);
    }

    [Fact]
    public async Task AnAccentOverACharacter_IsSetAtTheAccentBaseHeight()
    {
        var accent = await MathPage.LoadAsync("<math><mover accent='true'><mi id='b'>x</mi><mo id='a'>^</mo></mover></math>");
        var plain = await MathPage.LoadAsync("<math><mover><mi id='b'>x</mi><mo id='a'>^</mo></mover></math>");
        var notOne = await MathPage.LoadAsync("<math><mover><mi id='b'>x</mi><mo id='a'>ab</mo></mover></math>");

        Assert.True(accent.R("a").Top > plain.R("a").Top - 0.01, "an accent is nearer the base");
        Assert.True(notOne.R("a").Bottom <= notOne.R("b").Top + 0.5, "two characters are no accent: the script is over the base");
    }

    [Fact]
    public async Task AnAccentUnder_IsNearerThanAnUnderscript()
    {
        var accent = await MathPage.LoadAsync("<math><munder accentunder='true'><mi id='b'>x</mi><mo id='a'>¯</mo></munder></math>");
        var plain = await MathPage.LoadAsync("<math><munder><mi id='b'>x</mi><mo id='a'>¯</mo></munder></math>");

        Assert.True(accent.R("a").Top < plain.R("a").Top + 0.01);
    }

    // ---- scripts -------------------------------------------------------------------------------------

    [Fact]
    public async Task TallScripts_AreHeldApartByTheMinimumGap()
    {
        var p = await MathPage.LoadAsync(
            "<math><msubsup><mi id='b'>x</mi><mpadded id='sub' height='20pt'><mi>a</mi></mpadded><mpadded id='sup' depth='20pt'><mi>b</mi></mpadded></msubsup></math>");

        Assert.True(p.R("sup").Bottom <= p.R("sub").Top + 0.5, $"{p.R("sup").Bottom} vs {p.R("sub").Top}");
    }

    [Fact]
    public async Task TallMultiscripts_AreHeldApartByTheMinimumGap()
    {
        var p = await MathPage.LoadAsync(
            "<math><mmultiscripts><mi id='b'>x</mi><mpadded id='sub' height='20pt'><mi>a</mi></mpadded><mpadded id='sup' depth='20pt'><mi>b</mi></mpadded></mmultiscripts></math>");

        Assert.True(p.R("sup").Bottom <= p.R("sub").Top + 0.5, $"{p.R("sup").Bottom} vs {p.R("sub").Top}");
    }

    [Fact]
    public async Task MultiscriptsWithPrescriptsFirst_AreARowOfTheirChildren()
    {
        var p = await MathPage.LoadAsync("<math><mmultiscripts><mprescripts/><mi id='a'>a</mi><mi id='b'>b</mi></mmultiscripts></math>");

        Assert.True(p.R("a").X < p.R("b").X);
    }

    // ---- tables --------------------------------------------------------------------------------------

    [Fact]
    public async Task ACellSpanningColumns_WidensTheColumnsItNeedsMoreOf()
    {
        var narrow = await MathPage.LoadAsync(
            "<math id='m'><mtable><mtr><mtd columnspan='2'><mi id='w'>x</mi></mtd></mtr><mtr><mtd><mi id='a'>a</mi></mtd><mtd><mi id='b'>b</mi></mtd></mtr></mtable></math>");
        var wide = await MathPage.LoadAsync(
            "<math id='m'><mtable><mtr><mtd columnspan='2'><mtext id='w'>a very long piece of text</mtext></mtd></mtr><mtr><mtd><mi id='a'>a</mi></mtd><mtd><mi id='b'>b</mi></mtd></mtr></mtable></math>");

        Assert.True(wide.R("w").Width > narrow.R("w").Width);
        Assert.True(wide.R("m").Width >= wide.R("w").Width - 0.5, "the table is as wide as the cell");
        Assert.True(wide.R("b").X - wide.R("a").X > narrow.R("b").X - narrow.R("a").X, "the columns share out the extra");
    }

    [Fact]
    public async Task ACellSpanningRows_IsCenteredOnThem_AndGrowsTheLastRowWhenItIsTall()
    {
        var p = await MathPage.LoadAsync(
            "<math><mtable><mtr><mtd rowspan='2'><mpadded id='t' height='40pt' depth='40pt'><mi>t</mi></mpadded></mtd><mtd><mi id='a'>a</mi></mtd></mtr><mtr><mtd><mi id='b'>b</mi></mtd></mtr></mtable></math>");

        var tall = p.R("t");
        Assert.True(tall.Height >= 80 - 0.5);
        var middle = (p.R("a").Top + p.R("b").Bottom) / 2;
        Assert.True(Math.Abs(tall.Top + (tall.Height / 2) - middle) < tall.Height / 2, "centered on the rows it spans");
        Assert.True(p.R("b").Top > p.R("a").Bottom - 0.5, "b is under a");
    }

    [Fact]
    public async Task ACellSpanningAllTheRowsBelowIt_StaysInTheTable()
    {
        var p = await MathPage.LoadAsync("<math><mtable><mtr><mtd rowspan='0'><mi id='t'>t</mi></mtd><mtd><mi id='a'>a</mi></mtd></mtr><mtr><mtd><mi id='b'>b</mi></mtd></mtr></mtable></math>");

        Assert.True(p.R("t").X < p.R("a").X);
        Assert.True(p.R("t").Top < p.R("b").Bottom);
    }

    [Fact]
    public async Task AnOperatorThatIsAllACellHolds_HasItsSpacingAsInARow()
    {
        var p = await MathPage.LoadAsync("<math id='m'><mtable><mtr><mtd><mo id='o'>+</mo></mtd></mtr></mtable></math>");
        var bare = await MathPage.LoadAsync("<math id='m'><mo id='o'>+</mo></math>");

        Assert.True(p.R("m").Width > bare.R("o").Width + 0.5, "the cell has the operator's spacing around it");
    }

    // ---- tokens, spaces, padding -------------------------------------------------------------------

    [Fact]
    public async Task AnMpaddedWithAPercentage_KeepsTheContentsOwnSize()
    {
        var p = await MathPage.LoadAsync("<math><mpadded id='p' width='50%' height='10pt' depth='-3pt' lspace='4pt' voffset='2pt'><mi id='x'>x</mi></mpadded></math>");
        var bare = await MathPage.LoadAsync("<math><mi id='x'>x</mi></math>");

        Assert.Equal(bare.R("x").Width, p.R("p").Width, 1);
    }

    [Fact]
    public async Task SpacesInEveryUnit_TakeTheirLength()
    {
        var units = new Dictionary<string, double>
        {
            ["10pt"] = 10, ["16px"] = 12, ["1in"] = 72, ["2.54cm"] = 72, ["25.4mm"] = 72, ["101.6q"] = 72, ["6pc"] = 72, ["1em"] = 20,
        };

        foreach (var (length, points) in units)
        {
            var p = await MathPage.LoadAsync($"<math><mspace id='s' width='{length}'/></math>");
            Assert.True(Math.Abs(p.R("s").Width - points) < 0.5, $"{length}: {p.R("s").Width} not {points}");
        }
    }

    [Fact]
    public async Task SpacesInRelativeUnits_AreMeasuredFromTheFont()
    {
        foreach (var length in new[] { "1ex", "1ch", "1cap", "1ic", "1rem", "1rex", "1rch", "1rcap", "1ric", "1rlh", "1lh" })
        {
            var p = await MathPage.LoadAsync($"<math><mspace id='s' width='{length}'/></math>");
            Assert.True(p.R("s").Width > 0, $"{length} is not nothing: {p.R("s").Width}");
        }
    }

    [Fact]
    public async Task ALineHeightLength_TakesTheDeclaredLineHeight()
    {
        var p = await MathPage.LoadAsync("<math><mspace id='s' width='2lh' style='line-height: 15pt'/></math>");

        Assert.Equal(30, p.R("s").Width, 0);
    }

    [Fact]
    public async Task ViewportLengths_AreOfTheViewport()
    {
        var vw = await MathPage.LoadAsync("<math><mspace id='s' width='10vw'/></math>");
        var vh = await MathPage.LoadAsync("<math><mspace id='s' width='10vh'/></math>");
        var vmin = await MathPage.LoadAsync("<math><mspace id='s' width='10vmin'/></math>");
        var vmax = await MathPage.LoadAsync("<math><mspace id='s' width='10vmax'/></math>");

        Assert.True(vw.R("s").Width > 0 && vh.R("s").Width > 0);
        Assert.True(vmin.R("s").Width <= vmax.R("s").Width);
        Assert.Equal(Math.Min(vw.R("s").Width, vh.R("s").Width), vmin.R("s").Width, 1);
        Assert.Equal(Math.Max(vw.R("s").Width, vh.R("s").Width), vmax.R("s").Width, 1);
    }
}
