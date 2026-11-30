using PeachBrackets.Accessibility;
using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Tests;

/// <summary>LaTeX to MathML through the public API: the formula's spoken name (from the accessibility tree) and, with a script host, the markup the converter wrote.</summary>
public class TexMathCoverageTests
{
    private static readonly HtmlDocumentOptions Screen = new() { MediaType = MediaType.Screen, EnableTexMath = true };

    private sealed class CaptureHost : IScriptHost
    {
        public string Html { get; private set; } = string.Empty;

        public ValueTask RunAsync(ScriptHostServices services, CancellationToken cancellationToken = default)
        {
            Html = services.Document.Body!.OuterHtml;
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<string[]> NamesAsync(string body)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(body), new HtmlDocumentOptions { MediaType = MediaType.Screen, EnableTexMath = true });
        return [.. document.GetAccessibilityTree().Nodes.Where(n => n.Role == AccessibilityRole.Math).Select(n => n.Name)];
    }

    private static async Task<string> SpokenAsync(string tex) => Assert.Single(await NamesAsync("<p>$" + tex + "$</p>"));

    private static async Task<string> MarkupAsync(string body)
    {
        var host = new CaptureHost();
        await TestDocument.LoadAsync(TestDocument.Wrap(body), new HtmlDocumentOptions { MediaType = MediaType.Screen, EnableTexMath = true, ScriptHost = host });
        return host.Html;
    }

    [Theory]
    [InlineData(@"\frac{a}{b}", "a over b")]
    [InlineData(@"\dfrac{a}{b}", "a over b")]
    [InlineData(@"\tfrac{a}{b}", "a over b")]
    [InlineData(@"\displaystyle \frac12", "1 over 2")]
    [InlineData(@"\binom{n}{k}", "left parenthesis n over k right parenthesis")]
    [InlineData(@"\sqrt{x}", "the square root of x")]
    [InlineData(@"\sqrt[3]{x}", "the cube root of x")]
    [InlineData(@"x^2_i", "x sub i squared")]
    [InlineData(@"x_i^{2}", "x sub i squared")]
    [InlineData(@"x'", "x to the power prime, end power")]
    [InlineData(@"\sum_{i=0}^n i", "sum from i equals 0 to n i")]
    [InlineData(@"\sum\limits_i x", "sum from i x")]
    [InlineData(@"\int\nolimits_0^1 f", "integral sub 0 to the 1 power f")]
    [InlineData(@"\iint f", "double integral f")]
    [InlineData(@"\prod_{k}^{n}", "product from k to n")]
    [InlineData(@"\lim_{x\to 0} f", "lim under x implies 0 f")]
    [InlineData(@"\max_{x} f", "max under x f")]
    [InlineData(@"\sin^2 x", "sin squared x")]
    [InlineData(@"\operatorname{foo} x", "foo x")]
    [InlineData(@"\operatorname*{argmax}_x f", "argmax under x f")]
    public async Task FractionsRootsScriptsAndOperatorsAreSpokenAsTheirMeaning(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Theory]
    [InlineData(@"\mathbb{R}", "the real numbers")]
    [InlineData(@"\mathbf{x}1", "𝐱 1")]
    [InlineData(@"\mathrm{km}", "km")]
    [InlineData(@"\mathcal{L}", "ℒ")]
    [InlineData(@"\mathfrak{g}", "𝔤")]
    [InlineData(@"\mathsf{A}", "𝖠")]
    [InlineData(@"\mathtt{a}", "𝚊")]
    [InlineData(@"\mathit{h}", "ℎ")]
    [InlineData(@"\mathrm{12.5}", "12.5")]
    [InlineData(@"\mathbb{12}", "𝟙𝟚")]
    [InlineData(@"\mathbf{\alpha}", "alpha")]
    public async Task FontCommandsMapLettersAndDigitsToMathAlphanumerics(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Theory]
    [InlineData(@"\left( x \right)", "left parenthesis x right parenthesis")]
    [InlineData(@"\left. x \right|", "x vertical bar")]
    [InlineData(@"\left\{ x \right\}", "left brace x right brace")]
    [InlineData(@"\left\langle x \right\rangle", "left angle bracket x right angle bracket")]
    [InlineData(@"\left\backslash x \right\|", "∖ x double vertical bar")]
    [InlineData(@"\left\lfloor x \right\rfloor", "⌊ x ⌋")]
    [InlineData(@"\big( x \Big)", "left parenthesis x right parenthesis")]
    public async Task DelimitersFenceTheirContent(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Theory]
    [InlineData(@"\begin{pmatrix} a & b \\ c & d \end{pmatrix}", "left parenthesis table with 2 rows and 2 columns; row 1: a, b; row 2: c, d right parenthesis")]
    [InlineData(@"\begin{bmatrix} 1 \end{bmatrix}", "left bracket table with 1 row and 1 column; row 1: 1 right bracket")]
    [InlineData(@"\begin{Bmatrix}a\end{Bmatrix}", "left brace table with 1 row and 1 column; row 1: a right brace")]
    [InlineData(@"\begin{vmatrix}a\end{vmatrix}", "vertical bar table with 1 row and 1 column; row 1: a vertical bar")]
    [InlineData(@"\begin{Vmatrix}a\end{Vmatrix}", "double vertical bar table with 1 row and 1 column; row 1: a double vertical bar")]
    [InlineData(@"\begin{cases} a & b \\ c & d \end{cases}", "left brace table with 2 rows and 2 columns; row 1: a, b; row 2: c, d")]
    [InlineData(@"\begin{aligned} a &= b \\ c &= d \end{aligned}", "table with 2 rows and 2 columns; row 1: a, equals b; row 2: c, equals d")]
    [InlineData(@"\begin{array}{lcr|} a & b & c \end{array}", "table with 1 row and 3 columns; row 1: a, b, c")]
    [InlineData(@"\begin{smallmatrix}a\end{smallmatrix}", "table with 1 row and 1 column; row 1: a")]
    [InlineData(@"\begin{split}a\end{split}", "table with 1 row and 1 column; row 1: a")]
    [InlineData(@"\begin{matrix} a & b", "table with 1 row and 2 columns; row 1: a, b")]
    public async Task EnvironmentsBecomeTablesWithTheirFences(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Theory]
    [InlineData(@"\hat{x}", "x with ^ over it")]
    [InlineData(@"\widehat{xy}", "x y with ^ over it")]
    [InlineData(@"\vec{v}", "v with implies over it")]
    [InlineData(@"\underline{x}", "x under ¯")]
    [InlineData(@"\overbrace{x}", "x with ⏞ over it")]
    [InlineData(@"\overset{a}{b}", "b with a over it")]
    [InlineData(@"\stackrel{a}{b}", "b with a over it")]
    [InlineData(@"\underset{a}{b}", "b under a")]
    [InlineData(@"\pmod{n}", "left parenthesis mod n right parenthesis")]
    [InlineData(@"a \bmod b", "a mod b")]
    [InlineData(@"\boxed{x}", "x")]
    [InlineData(@"\cancel{x}", "x")]
    [InlineData(@"\mathbin{+}", "plus")]
    [InlineData(@"\mathrel{=}", "equals")]
    [InlineData(@"\scriptstyle x", "x")]
    [InlineData(@"\textstyle y", "y")]
    [InlineData(@"\scriptscriptstyle z", "z")]
    public async Task AccentsOverAndUnderSettersAndStylesKeepTheirBase(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Theory]
    [InlineData(@"\text{hello world}", "hello world")]
    [InlineData(@"\textbf{b}", "b")]
    [InlineData(@"\textit{i}", "i")]
    [InlineData(@"\textsf{s}", "s")]
    [InlineData(@"\texttt{t}", "t")]
    [InlineData(@"\text{a{b}c}", "a{b}c")]
    [InlineData(@"\textdollar", "$")]
    [InlineData(@"a~b", "a b")]
    [InlineData(@"a % comment" + "\n b", "a b")]
    [InlineData(@"\% \# \_ \&", "percent # _ &")]
    [InlineData(@"[x] (y) |z|", "left bracket x right bracket left parenthesis y right parenthesis vertical bar z vertical bar")]
    [InlineData(@"\| x \|", "double vertical bar x double vertical bar")]
    [InlineData(@"\{ x \}", "left brace x right brace")]
    [InlineData(@"\alpha \infty \leq \rightarrow", "alpha infinity is less than or equal to implies")]
    public async Task TextSymbolsAndPunctuationAreReadAsWritten(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Theory]
    [InlineData(@"\unknown", @"\unknown")]
    [InlineData(@"}", "}")]
    [InlineData(@"a & b", "a & b")]
    [InlineData(@"a \\ b", @"a \\ b")]
    [InlineData(@"\end{x}", @"\end x")]
    [InlineData(@"\begin{foo} a \end{foo}", @"\begin{foo}")]
    [InlineData(@"\left( x", @"left parenthesis x \left")]
    [InlineData(@"x \right)", @"x \right right parenthesis")]
    [InlineData(@"\frac{a", "the fraction with numerator a { and denominator")]
    [InlineData(@"\frac", "the fraction with numerator and denominator")]
    [InlineData(@"\sqrt", "the square root of , end root")]
    [InlineData(@"\sqrt[2", "the square root of , end root")]
    [InlineData(@"x^", "x to the power , end power")]
    [InlineData(@"x_", "x sub")]
    public async Task WhatCannotBeConvertedShowsWhereTheFormulaWentWrong(string tex, string spoken) =>
        Assert.Equal(spoken, await SpokenAsync(tex));

    [Fact]
    public async Task EdgeCasesOfArgumentsAndEndsOfInputAreHandled()
    {
        var html = await MarkupAsync(@"<p>$\frac{}{x}$ $a\$ $\frac\alpha\beta$ $\frac\\{a}$ $x@y$ $a\ldots b \cdots c$ $\left$ \(a\\)</p>");

        Assert.Contains("<mfrac><mrow></mrow><mi>x</mi></mfrac>", html);
        Assert.Contains("<mo stretchy=\"false\">…</mo>", html);
        Assert.Contains("<mo stretchy=\"false\">⋯</mo>", html);
        Assert.Contains("<mo>@</mo>", html);
        Assert.Contains("<annotation encoding=\"application/x-tex\">a\\</annotation>", html);
        Assert.Contains("<mfrac><mi>α</mi><mi>β</mi></mfrac>", html);
        Assert.Contains("<merror><mtext>\\\\</mtext></merror>", html);
        Assert.Contains("<merror><mtext>\\left</mtext></merror>", html);
    }

    [Fact]
    public async Task SpacesAndEmptyFormulasProduceNoSpeech()
    {
        foreach (var tex in new[] { @"\, \: \; \! \quad \qquad", @"\phantom{x}", @"\vphantom{x}", @"\limits", @"\operatorname" })
            Assert.Equal(string.Empty, await SpokenAsync(tex));
    }

    [Fact]
    public async Task ErrorsAreMarkedAsMerrorElements()
    {
        var html = await MarkupAsync(@"<p>$\unknown{x}$</p><p>$\begin{foo} a \end{foo}$</p><p>$\left( x$</p>");

        Assert.Contains("<merror><mtext>\\unknown</mtext></merror>", html);
        Assert.Contains("<merror><mtext>\\begin{foo}</mtext></merror>", html);
        Assert.Contains("<merror><mtext>\\left</mtext></merror>", html);
    }

    [Fact]
    public async Task TheMarkupHasTheStructureOfTheFormula()
    {
        var html = await MarkupAsync(@"<p>$\frac{a}{b}$ $\sqrt[3]{x}$ $x_i^2$ $\sum_{k}^{n} k$ $\binom{n}{k}$ $\begin{cases} 1 & a \\ 2 & b \end{cases}$ $\tfrac12 \dfrac12$ $\hat{x}\underline{y}$</p>");

        Assert.Contains("<mfrac>", html);
        Assert.Contains("<mroot>", html);
        Assert.Contains("<msubsup>", html);
        Assert.Contains("<munderover>", html);
        Assert.Contains("linethickness=\"0\"", html);
        Assert.Contains("<mtable", html);
        Assert.Contains("columnalign=\"left left\"", html);
        Assert.Contains("columnspacing=\"1em\"", html);
        Assert.Contains("displaystyle=\"true\"", html);
        Assert.Contains("displaystyle=\"false\"", html);
        Assert.Contains("<mover accent=\"true\">", html);
        Assert.Contains("<munder accentunder=\"true\">", html);
        Assert.Contains("encoding=\"application/x-tex\"", html);
    }

    [Fact]
    public async Task ArrayColumnsAndAlignedEnvironmentsAreAlignedAsDeclared()
    {
        var html = await MarkupAsync(@"<p>$\begin{array}{l|cr} a & b & c \end{array}$</p><p>$\begin{aligned} a &= b \end{aligned}$</p>");

        Assert.Contains("columnalign=\"left center right\"", html);
        Assert.Contains("columnalign=\"right left\"", html);
        Assert.Contains("columnspacing=\"0em\"", html);
    }

    [Fact]
    public async Task StyleSwitchesWrapTheRestOfTheirGroupInAnMstyle()
    {
        var html = await MarkupAsync(@"<p>$\displaystyle a$ $\textstyle b$ $\scriptstyle c$ $\scriptscriptstyle d$</p>");

        Assert.Contains("<mstyle displaystyle=\"true\">", html);
        Assert.Contains("<mstyle displaystyle=\"false\">", html);
        Assert.Contains("scriptlevel=\"1\"", html);
        Assert.Contains("scriptlevel=\"2\"", html);
    }

    [Fact]
    public async Task SpacingCommandsBecomeMspaceOfTheirWidthInEm()
    {
        var html = await MarkupAsync(@"<p>$a\,b\;c\!d\quad e\qquad f$</p>");

        Assert.Contains("<mspace width=\"0.1667em\">", html);
        Assert.Contains("<mspace width=\"0.2778em\">", html);
        Assert.Contains("<mspace width=\"-0.1667em\">", html);
        Assert.Contains("<mspace width=\"1em\">", html);
        Assert.Contains("<mspace width=\"2em\">", html);
    }

    [Fact]
    public async Task NumbersKeepTheirDecimalPointAndOperatorsAreEscaped()
    {
        var html = await MarkupAsync(@"<p>$x=1.5+.25$ $a&lt;b&gt;c-d*e$ $&quot;$</p>");

        Assert.Contains("<mn>1.5</mn>", html);
        Assert.Contains("<mn>.25</mn>", html);
        Assert.Contains("<mo>&lt;</mo>", html);
        Assert.Contains("<mo>&gt;</mo>", html);
        Assert.Contains("<mo>−</mo>", html);
        Assert.Contains("<mo>∗</mo>", html);
    }

    [Fact]
    public async Task StyledDigitsAndLetterRunsFollowTheFontCommand()
    {
        var html = await MarkupAsync(@"<p>$\mathbf{12.5}$ $\mathrm{abc}$ $\mathbb{N}$</p>");

        Assert.Contains("<mn>𝟏𝟐.𝟓</mn>", html);
        Assert.Contains("<mi mathvariant=\"normal\">abc</mi>", html);
        Assert.Contains("<mi>ℕ</mi>", html);
    }

    [Theory]
    [InlineData("B", "ℬ")]
    [InlineData("E", "ℰ")]
    [InlineData("F", "ℱ")]
    [InlineData("H", "ℋ")]
    [InlineData("I", "ℐ")]
    [InlineData("L", "ℒ")]
    [InlineData("M", "ℳ")]
    [InlineData("R", "ℛ")]
    [InlineData("A", "𝒜")]
    [InlineData("e", "ℯ")]
    [InlineData("g", "ℊ")]
    [InlineData("o", "ℴ")]
    [InlineData("a", "𝒶")]
    public async Task ScriptLettersUseTheLetterlikeSymbolsWhereUnicodeHasThem(string letter, string expected)
    {
        var html = await MarkupAsync(@"<p>$\mathcal{" + letter + "}$</p>");

        Assert.Contains("<mi>" + expected + "</mi>", html);
    }

    [Theory]
    [InlineData("C", "ℭ")]
    [InlineData("H", "ℌ")]
    [InlineData("I", "ℑ")]
    [InlineData("R", "ℜ")]
    [InlineData("Z", "ℨ")]
    [InlineData("A", "𝔄")]
    public async Task FrakturCapitalsUseTheLetterlikeSymbolsWhereUnicodeHasThem(string letter, string expected)
    {
        var html = await MarkupAsync(@"<p>$\mathfrak{" + letter + "}$</p>");

        Assert.Contains("<mi>" + expected + "</mi>", html);
    }

    [Theory]
    [InlineData("C", "ℂ")]
    [InlineData("H", "ℍ")]
    [InlineData("N", "ℕ")]
    [InlineData("P", "ℙ")]
    [InlineData("Q", "ℚ")]
    [InlineData("R", "ℝ")]
    [InlineData("Z", "ℤ")]
    [InlineData("A", "𝔸")]
    [InlineData("a", "𝕒")]
    public async Task BlackboardLettersUseTheLetterlikeSymbolsWhereUnicodeHasThem(string letter, string expected)
    {
        var html = await MarkupAsync(@"<p>$\mathbb{" + letter + "}$</p>");

        Assert.Contains("<mi>" + expected + "</mi>", html);
    }

    [Theory]
    [InlineData("mathbf", "A", "𝐀")]
    [InlineData("mathbf", "a", "𝐚")]
    [InlineData("mathsf", "Z", "𝖹")]
    [InlineData("mathtt", "Z", "𝚉")]
    [InlineData("mathit", "A", "𝐴")]
    [InlineData("mathfrak", "a", "𝔞")]
    [InlineData("mathcal", "a", "𝒶")]
    public async Task OtherAlphabetsShiftTheCodePointsOfTheirRange(string command, string letter, string expected)
    {
        var html = await MarkupAsync(@"<p>$\" + command + "{" + letter + "}$</p>");

        Assert.Contains("<mi>" + expected + "</mi>", html);
    }

    [Fact]
    public async Task AFontCommandLeavesCharactersWithNoStyledFormAlone()
    {
        var html = await MarkupAsync(@"<p>$\mathcal{1} \mathfrak{2} \mathit{3} \mathbf{+}$</p>");

        Assert.Contains("<mn>1</mn>", html);
        Assert.Contains("<mn>2</mn>", html);
        Assert.Contains("<mn>3</mn>", html);
    }

    // ---- delimiters in the document -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AllTheDelimiterFormsInRunningTextAreFormulas()
    {
        var names = await NamesAsync(@"<p>inline \(a+b\) and $c$ then \[\frac{d}{e}\] and $$\sqrt{f}$$ done</p>");

        Assert.Equal(["a plus b", "c", "d over e", "the square root of f"], names);
    }

    [Fact]
    public async Task DisplayDelimitersMakeBlockFormulas()
    {
        var html = await MarkupAsync(@"<p>\[x\] $$y$$ \(z\) $w$</p>");

        Assert.Equal(2, CountOf(html, "display=\"block\""));
        Assert.Equal(2, CountOf(html, "display=\"inline\""));
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    [Fact]
    public async Task PricesEscapedDollarsAndUnclosedDelimitersStayText()
    {
        var names = await NamesAsync(@"<p>It costs $5 or $10.50 today, \$x\$ is escaped, $ a $ has spaces, \(open and $$open</p>");

        Assert.Empty(names);
    }

    [Fact]
    public async Task TextBeforeBetweenAndAfterFormulasIsKept()
    {
        var html = await MarkupAsync("<p id=p>before $a$ middle \\(b\\) after</p>");

        Assert.Contains("before", html);
        Assert.Contains("middle", html);
        Assert.Contains("after", html);
        Assert.Equal(["a", "b"], await NamesAsync("<p>before $a$ middle \\(b\\) after</p>"));
    }

    [Fact]
    public async Task ADollarFormulaCannotBeFollowedByADigit()
    {
        var names = await NamesAsync("<p>$a$1 and ok</p>");

        Assert.Empty(names);
    }

    [Fact]
    public async Task MarkdownMathElementsAreReplacedByTheirFormula()
    {
        var names = await NamesAsync(
            "<span class=\"math\">\\(x^2\\)</span><div class=\"math\">\\[\\frac{a}{b}\\]</div><span class=\"math inline\">$$y$$</span><span class=\"math\">$z$</span><span class=\"math\">w+1</span>");

        Assert.Equal(["x squared", "a over b", "y", "z", "w plus 1"], names);
    }

    [Fact]
    public async Task AMathDivIsADisplayFormulaAndASpanIsInline()
    {
        var html = await MarkupAsync("<div class=\"math\">a+b</div><span class=\"math\">c</span><div class=\"math\">\\(d\\)</div><span class=\"math\">\\[e\\]</span>");

        Assert.Equal(3, CountOf(html, "display=\"block\""));
        Assert.Equal(1, CountOf(html, "display=\"inline\""));
    }

    [Fact]
    public async Task AMathElementWithMarkupInsideOrNothingInsideIsLeftAlone()
    {
        var names = await NamesAsync("<span class=\"math\"><b>x</b></span><span class=\"math\">  </span><span class=\"math\">$$</span><span class=\"math\">\\(\\)</span>");

        Assert.Empty(names);
    }

    [Fact]
    public async Task MathClassOnOtherElementsDoesNotMakeThemFormulas()
    {
        var names = await NamesAsync("<p class=\"math\">\\(x\\)</p>");

        Assert.Equal(["x"], names);
    }

    [Theory]
    [InlineData("code")]
    [InlineData("pre")]
    [InlineData("kbd")]
    [InlineData("samp")]
    [InlineData("textarea")]
    [InlineData("style")]
    [InlineData("script")]
    public async Task CodeLikeElementsAreNeverMath(string tag)
    {
        var names = await NamesAsync($"<{tag}>$x^2$ \\(y\\)</{tag}>");

        Assert.Empty(names);
    }

    [Fact]
    public async Task TextInsideAnExistingMathOrSvgElementIsNotRewritten()
    {
        var names = await NamesAsync("<math><mtext>$x$</mtext></math><svg width=10 height=10><text>$y$</text></svg>");

        Assert.Single(names);
    }

    [Fact]
    public async Task WithTexMathOffTheDelimitersAreJustText()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<p>$x^2$</p>"), new HtmlDocumentOptions { MediaType = MediaType.Screen });

        Assert.DoesNotContain(document.GetAccessibilityTree().Nodes, n => n.Role == AccessibilityRole.Math);
    }

    // ---- with a script host the formulas are elements in the tree the host sees ------------------------------------------------------

    [Fact]
    public async Task AScriptHostSeesTheFormulaAsMathElements()
    {
        var html = await MarkupAsync("<p>see $x^2$</p><span class=\"math\">\\(y\\)</span>");

        Assert.Contains("<math display=\"inline\">", html);
        Assert.Contains("<msup>", html);
        Assert.Contains("<annotation encoding=\"application/x-tex\">x^2</annotation>", html);
        Assert.Contains("<annotation encoding=\"application/x-tex\">y</annotation>", html);
    }

    [Fact]
    public async Task TheSourceIsEscapedInTheAnnotation()
    {
        var html = await MarkupAsync("<p>$a&lt;b&gt;c&amp;d$</p>");

        Assert.Contains("a&lt;b&gt;c&amp;d", html);
    }
}
