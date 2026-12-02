namespace PeachBrackets.Scripting.Tests;

/// <summary>The style sheet object model a page reaches: constructed sheets, rules, adopting sheets and the sheet of a style element.</summary>
public class CssomScriptTests
{
    private static async Task<List<string>> LogAsync(string script, string body = "")
    {
        var logger = new CollectingLogger();
        var host = new JintScriptHost(new JintScriptOptions { Logger = logger });
        var context = await TestDocument.NewContextAsync();
        using var document = await HtmlDocument.LoadAsync(
            TestDocument.Wrap(body + "<script>" + script + "</script>"),
            context,
            new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = host, MeasuringCanvasFactory = () => context.CreateCanvas(1, 1) });
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task ASheetListsAndChangesItsRules()
    {
        var log = await LogAsync("""
            var sheet = new CSSStyleSheet();
            sheet.replaceSync('a { top: 1px } @media print { b { top: 2px } }');
            console.log([sheet.cssRules.length, sheet.cssRules[0].type, sheet.cssRules[0] instanceof CSSStyleRule, sheet.cssRules[1] instanceof CSSMediaRule].join());
            var rule = sheet.cssRules[0];
            rule.style.setProperty('color', 'blue');
            rule.selectorText = 'p, i';
            console.log([rule.selectorText, rule.style.getPropertyValue('color'), rule.style === rule.style, rule.parentStyleSheet === sheet].join('|'));
            sheet.insertRule('u { top: 3px }', 1);
            sheet.deleteRule(0);
            console.log(sheet.cssRules.length + ' ' + sheet.cssRules[0].cssText.replace(/\s+/g, ' '));
            var media = sheet.cssRules[1];
            console.log([media.media.mediaText, media.cssRules.length, media.cssRules[0].parentRule === media].join());
            try { sheet.deleteRule(9); } catch (e) { console.log(e.name); }
            try { sheet.insertRule('not css', 0); } catch (e) { console.log(e.name); }
            """);

        Assert.Equal(["2,1,true,true", "p, i|rgb(0, 0, 255)|true|true", "2 u { top: 3px }", "print,1,true", "IndexSizeError", "SyntaxError"], log);
    }

    [Fact]
    public async Task AdoptedSheets_StyleTheDocument_AndFollowChangesToTheSheet()
    {
        var log = await LogAsync("""
            var sheet = new CSSStyleSheet();
            sheet.replaceSync('p { color: red }');
            document.adoptedStyleSheets = [sheet];
            var p = document.getElementById('p');
            console.log(getComputedStyle(p).color + ' ' + (document.adoptedStyleSheets[0] === sheet));
            sheet.insertRule('p { color: blue }', 1);
            console.log(getComputedStyle(p).color);
            sheet.disabled = true;
            console.log(getComputedStyle(p).color);
            try { document.adoptedStyleSheets = [{}]; } catch (e) { console.log(e.name); }
            """, "<p id=p>x</p>");

        Assert.Equal(["rgb(255, 0, 0) true", "rgb(0, 0, 255)", "rgb(0, 0, 0)", "TypeError"], log);
    }

    [Fact]
    public async Task TheSheetOfAStyleElement_CanBeChanged_AndTheDocumentFollows()
    {
        var log = await LogAsync("""
            var style = document.getElementById('s');
            var sheet = style.sheet;
            console.log([Array.prototype.indexOf.call(document.styleSheets, sheet) >= 0, sheet.ownerNode === style, sheet.cssRules.length].join());
            var p = document.getElementById('p');
            console.log(getComputedStyle(p).color);
            sheet.insertRule('p { color: blue }', 1);
            console.log(getComputedStyle(p).color);
            try { sheet.replaceSync('p {}'); } catch (e) { console.log(e.name); }
            """, "<style id=s>p { color: red }</style><p id=p>x</p>");

        Assert.Equal(["true,true,1", "rgb(255, 0, 0)", "rgb(0, 0, 255)", "NotAllowedError"], log);
    }

    [Fact]
    public async Task AStyleHasAnAttributeForEachProperty()
    {
        var log = await LogAsync("""
            var p = document.getElementById('p');
            p.style.backgroundColor = 'red';
            p.style['margin-top'] = '3px';
            p.style.cssFloat = 'left';
            p.style.webkitBackdropFilter = 'none';
            console.log([p.style.backgroundColor, p.style.marginTop, p.style['background-color'], p.style.cssFloat, p.style.webkitBackdropFilter, 'WebkitBackdropFilter' in p.style].join('|'));
            p.style.notAProperty = 'x';
            console.log(p.style.notAProperty + ' ' + p.style.length + ' ' + p.style.getPropertyValue('not-a-property') + '|' + ('color' in getComputedStyle(p)) + ('nonsense' in getComputedStyle(p)));
            """, "<p id=p></p>");

        Assert.Equal(["red|3px|red|left|none|true", "x 4 |truefalse"], log);
    }

    [Fact]
    public async Task ADialogOpensAndClosesAsAScriptAsksIt()
    {
        var log = await LogAsync("""
            var d = document.getElementById('d');
            d.addEventListener('close', function () { console.log('closed:' + d.returnValue); });
            d.showModal();
            console.log([d.open, document.activeElement.id].join());
            try { d.show(); } catch (e) { console.log(e.name); }
            d.close('ok');
            console.log([d.open, d.returnValue, document.activeElement.id].join());
            """, "<button id=b></button><dialog id=d><button id=i></button></dialog><script>document.getElementById('b').focus();</script>");

        Assert.Equal(["true,i", "InvalidStateError", "false,ok,b", "closed:ok"], log);
    }

    [Fact]
    public async Task EveryKindOfRule_HasItsOwnInterface_AndTheListsEnumerate()
    {
        var log = await LogAsync("""
            var sheet = new CSSStyleSheet();
            sheet.replaceSync('@namespace svg url(http://www.w3.org/2000/svg); @layer a, b; @layer c { p { top: 1px } } @supports (display: grid) { p { top: 2px } } '
                + '@container card (min-width: 1px) { p { top: 3px } } @page { margin: 1cm } @font-face { font-family: F } @keyframes k { from { top: 0 } } '
                + '@counter-style cs { system: cyclic; symbols: "x" } @property --p { syntax: "<length>"; inherits: false; initial-value: 0px } p { top: 4px }');
            var names = [];
            for (var i = 0; i < sheet.cssRules.length; i++) names.push(Object.prototype.toString.call(sheet.cssRules[i]).slice(8, -1));
            console.log(names.join());
            console.log(Object.keys(sheet.cssRules).join());
            console.log(sheet.cssRules.item(0) === sheet.cssRules[0]);
            console.log(String(sheet.cssRules[100]));
            var sheets = document.styleSheets;
            console.log(sheets.length + ' ' + Object.keys(sheets).join() + ' ' + (sheets[0] instanceof CSSStyleSheet) + ' ' + String(sheets[7]));
            """, "<style>a { top: 0 }</style>");

        Assert.Equal(
        [
            "CSSNamespaceRule,CSSLayerStatementRule,CSSLayerBlockRule,CSSSupportsRule,CSSContainerRule,CSSPageRule,CSSFontFaceRule,CSSKeyframesRule,CSSCounterStyleRule,CSSPropertyRule,CSSStyleRule",
            "0,1,2,3,4,5,6,7,8,9,10",
            "true",
            "undefined",
            "2 0,1 true undefined",
        ], log);
    }

    [Fact]
    public async Task ASheetOfAShadowRoot_IsListedAndReplaceSettlesAsAPromise()
    {
        var log = await LogAsync("""
            var host = document.getElementById('h');
            var root = host.attachShadow({ mode: 'open' });
            root.innerHTML = '<style>b { top: 1px }</style>';
            console.log(root.styleSheets.length + ' ' + root.styleSheets[0].cssRules.length);
            var adopted = new CSSStyleSheet();
            adopted.replaceSync('i { top: 1px }');
            root.adoptedStyleSheets = [adopted];
            console.log(root.adoptedStyleSheets.length + ' ' + (root.adoptedStyleSheets[0] === adopted));
            adopted.replace('u { top: 2px }').then(function (sheet) { console.log('resolved ' + (sheet === adopted) + ' ' + sheet.cssRules.length); });
            CSSStyleSheet.prototype.replace.call({}, 'a { top: 1px }').then(function () { console.log('also resolved'); }, function (e) { console.log('rejected ' + e.name); });
            """, "<div id=h></div>");

        Assert.Equal(["1 1", "1 true"], log.Take(2));
        Assert.Contains("resolved true 1", log);
        Assert.Contains("rejected TypeError", log);
    }
}
