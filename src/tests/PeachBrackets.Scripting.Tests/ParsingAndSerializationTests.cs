using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>XMLSerializer, outerHTML and insertAdjacentHTML, the HTML*Unsafe parsing methods and the streaming ones: what a script sees.</summary>
public class ParsingAndSerializationTests
{
    private static async Task<List<string>> LogAsync(string script)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("<div id='t'></div><script>" + script + "</script>"), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task XMLSerializer_SerializesAnAttributeNode()
    {
        var log = await LogAsync("""
            var attr = document.createAttribute('a'); attr.value = 'x';
            Log.info(typeof new XMLSerializer().serializeToString(attr));
            """);

        Assert.Single(log);
        Assert.Equal("string", log[0]);
    }

    [Fact]
    public async Task XMLSerializer_WritesNamespacesPrefixesAndEscapes()
    {
        var log = await LogAsync("""
            var s = new XMLSerializer();
            var doc = new DOMParser().parseFromString('<root xmlns="urn:a" xmlns:p="urn:p"><p:child p:attr="a&amp;b &lt;"><![CDATA[x]]></p:child><!--c--><?pi data?><empty/></root>', 'text/xml');
            Log.info(s.serializeToString(doc));
            var el = new Document().createElement('r');
            el.setAttributeNS('urn:q', 'q:name', 'v\n');
            Log.info(s.serializeToString(el));
            Log.info(s.serializeToString(document.createElement('br')));
            Log.info(s.serializeToString(document.createTextNode('a<b&c')));
            try { s.serializeToString({}); } catch (e) { Log.info(e instanceof TypeError); }
            """);

        Assert.Equal(
        [
            "<root xmlns=\"urn:a\" xmlns:p=\"urn:p\"><p:child p:attr=\"a&amp;b &lt;\"><![CDATA[x]]></p:child><!--c--><?pi data?><empty/></root>",
            "<r xmlns:ns1=\"urn:q\" ns1:name=\"v&#10;\"/>",
            "<br xmlns=\"http://www.w3.org/1999/xhtml\" />",
            "a&lt;b&amp;c",
            "true",
        ],
            log);
    }

    [Fact]
    public async Task ParsedXmlDocuments_AreDocuments_WithNoLocation_AndPlainElementsHaveNoNamespace()
    {
        var log = await LogAsync("""
            var x = new DOMParser().parseFromString('<a/>', 'text/xml');
            Log.info([x instanceof XMLDocument, x instanceof Document, String(x.location), String(x.documentElement.namespaceURI), String(x.createElement('q').namespaceURI)].join('|'));
            Log.info(document.implementation.createDocument(null, 'z') instanceof XMLDocument);
            """);

        Assert.Equal(["false|true|null|null|null", "true"], log);
    }

    [Fact]
    public async Task OuterHtml_CanBeSet_AndInsertAdjacentHtmlChecksTheParent()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.outerHTML = '<p id="n">a</p><b>b</b>';
            Log.info(document.body.innerHTML.indexOf('<p id="n">a</p><b>b</b>') >= 0);
            var loose = document.createElement('div');
            try { loose.insertAdjacentHTML('beforebegin', '<i></i>'); } catch (e) { Log.info(e.name); }
            try { document.documentElement.insertAdjacentHTML('afterend', '<i></i>'); } catch (e) { Log.info(e.name); }
            try { document.documentElement.outerHTML = '<x></x>'; } catch (e) { Log.info(e.name); }
            var d = document.createElement('div'); d.innerHTML = 'x';
            d.innerHTML = undefined; Log.info(d.innerHTML);
            d.innerHTML = null; Log.info('[' + d.innerHTML + ']');
            """);

        Assert.Equal(["true", "NoModificationAllowedError", "NoModificationAllowedError", "NoModificationAllowedError", "undefined", "[]"], log);
    }

    [Fact]
    public async Task UnsafeParsingMethods_PutMarkupInPlace()
    {
        var log = await LogAsync("""
            var host = document.createElement('div');
            host.innerHTML = '<b id="m"></b>';
            var m = host.firstChild;
            m.beforeHTMLUnsafe('<i>1</i>'); m.afterHTMLUnsafe('<u>2</u>');
            host.appendHTMLUnsafe('<s>3</s>'); host.prependHTMLUnsafe('<q>0</q>');
            Log.info(host.innerHTML);
            m.replaceWithHTMLUnsafe('<em>x</em>');
            Log.info(host.innerHTML);
            host.setHTMLUnsafe('<p>fresh</p>');
            Log.info(host.innerHTML);
            Log.info(Document.parseHTMLUnsafe('<title>T</title><p>q</p>').title);
            """);

        Assert.Equal(["<q>0</q><i>1</i><b id=\"m\"></b><u>2</u><s>3</s>", "<q>0</q><i>1</i><em>x</em><u>2</u><s>3</s>", "<p>fresh</p>", "T"], log);
    }

    [Fact]
    public async Task StreamHtmlUnsafe_ParsesWhatIsWritten_AndClearsFirst()
    {
        var log = await LogAsync("""
            (async function () {
                var host = document.createElement('div');
                host.innerHTML = '<span>old</span>';
                var writable = host.streamHTMLUnsafe();
                Log.info(writable instanceof WritableStream);
                Log.info('[' + host.innerHTML + ']');
                var w = writable.getWriter();
                await w.write('<b>a');
                await w.write('b</b>c');
                Log.info(host.innerHTML);
                await w.close();
                var after = document.createElement('div');
                after.innerHTML = '<i id="r">r</i>';
                var w2 = after.firstChild.streamAppendHTMLUnsafe().getWriter();
                await w2.write('+');
                await w2.close();
                Log.info(after.innerHTML);
            })();
            """);

        Assert.Equal(["true", "[]", "<b>ab</b>c", "<i id=\"r\">r+</i>"], log);
    }

    [Fact]
    public async Task MathMLElements_AreNodesAScriptCanReach_WithTheirTextAndEndTags()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mspace id="s" width="1em"/><mfrac id="f"><mi>x</mi><mn>2</mn></mfrac></math>';
            Log.info([document.getElementById('s') !== null, document.getElementById('f').children.length, document.getElementById('f').textContent].join('|'));
            Log.info(t.innerHTML);
            var parsed = new DOMParser().parseFromString('<math><mi id="m">y</mi></math>', 'text/html');
            Log.info(parsed.getElementById('m').textContent);
            """);

        Assert.Equal(
        [
            "true|2|x2",
            "<math><mspace id=\"s\" width=\"1em\"></mspace><mfrac id=\"f\"><mi>x</mi><mn>2</mn></mfrac></math>",
            "y",
        ],
            log);
    }

    [Fact]
    public async Task SelfClosingForeignElements_AreSerializedWithAnEndTag()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<svg><path d="M0 0"/><rect/></svg><br>';
            Log.info(t.innerHTML);
            """);

        Assert.Equal(["<svg><path d=\"M0 0\"></path><rect></rect></svg><br>"], log);
    }

    [Fact]
    public async Task DocumentFonts_IsAnIterableSetThatHasAlreadyLoaded()
    {
        var log = await LogAsync("""
            Log.info([[...document.fonts].length, document.fonts.size, document.fonts === document.fonts, document.fonts.check('12px x')].join('|'));
            for (const face of document.fonts) Log.info('never');
            document.fonts.ready.then(() => Log.info('ready'));
            Promise.allSettled([...document.fonts].map(f => f.load())).then(r => Log.info('settled ' + r.length));
            """);

        Assert.Equal(["0|0|true|true"], log.Take(1));
        Assert.Equal(["ready", "settled 0"], log.Skip(1).Order());
    }

    [Fact]
    public async Task MathMLElements_HaveTheRectangleTheFormulaGaveThem()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mfrac id="f"><mspace id="n" width="30px" height="10px"/><mspace id="d" width="20px" height="10px"/></mfrac></math>';
            var n = document.getElementById('n').getBoundingClientRect(), d = document.getElementById('d').getBoundingClientRect(), f = document.getElementById('f').getBoundingClientRect();
            Log.info([Math.round(n.width), Math.round(d.width), n.height > 0, n.bottom <= d.top, f.width >= n.width, Math.round((n.left + n.right) / 2) === Math.round((d.left + d.right) / 2)].join('|'));
            """);

        Assert.Equal(["30|20|true|true|true|true"], log);
    }

    [Fact]
    public async Task FontFace_IsAConstructorWithAStatus_AndDocumentFontsHoldsFaces()
    {
        var log = await LogAsync("""
            var face = new FontFace('Probe', 'url(/missing.woff)', { weight: '700' });
            Log.info([face.family, face.status, face.weight, face.style].join('|'));
            Log.info([document.fonts.add(face) === document.fonts, document.fonts.size, document.fonts.has(face), document.fonts.check('12px Probe')].join('|'));
            var bad = new FontFace('Bad', 'not a source');
            Log.info(bad.status);
            bad.loaded.catch(e => Log.info('rejected ' + e.name));
            face.load().catch(e => Log.info('load failed ' + e.name + ' ' + face.status));
            Log.info([[...document.fonts].length, document.fonts.delete(face), document.fonts.size].join('|'));
            try { FontFace('x', 'y'); } catch (e) { Log.info(e instanceof TypeError); }
            """);

        Assert.Equal(["Probe|unloaded|700|normal", "true|1|true|false", "error"], log.Take(3));
        Assert.Equal(["1|true|0", "load failed NetworkError error", "rejected SyntaxError", "true"], log.Skip(3).Order());
    }

    [Fact]
    public async Task MathMLStyleAttributes_MapToCss_AndTheDeprecatedAndInvalidOnesDoNot()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mi id="a" mathcolor="#0f0" mathbackground="red" mathsize="30Px">x</mi><mi id="b" color="red" mathcolor="nothing" mathbackground="nothing" mathsize="big">y</mi><mi id="c" dir="RTL">z</mi></math>';
            var a = getComputedStyle(document.getElementById('a')), b = getComputedStyle(document.getElementById('b')), c = getComputedStyle(document.getElementById('c'));
            Log.info([a.color, a.backgroundColor, a.fontSize].join('|'));
            Log.info([b.color, b.backgroundColor, b.fontSize === getComputedStyle(t).fontSize].join('|'));
            Log.info([c.direction, getComputedStyle(t).direction].join('|'));
            """);

        Assert.Equal(["rgb(0, 255, 0)|rgb(255, 0, 0)|30px", "rgb(0, 0, 0)|rgba(0, 0, 0, 0)|true", "rtl|ltr"], log);
    }

    [Fact]
    public async Task AFocusedElement_MatchesFocusInTheStyleAScriptReads_ForHtmlAndMathMl()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<style>.e { background-color: rgb(0, 0, 255) } .e:focus { background-color: rgb(0, 255, 0) }</style><div id="d" class="e" tabindex="1">d</div><math><mi id="m" class="e" tabindex="1">x</mi></math>';
            for (var id of ['d', 'm']) {
                var el = document.getElementById(id);
                el.focus();
                Log.info(id + ':' + (document.activeElement === el) + ':' + getComputedStyle(el).backgroundColor);
                el.blur();
                Log.info(id + ':' + getComputedStyle(el).backgroundColor);
            }
            """);

        Assert.Equal(["d:true:rgb(0, 255, 0)", "d:rgb(0, 0, 255)", "m:true:rgb(0, 255, 0)", "m:rgb(0, 0, 255)"], log);
    }

    [Fact]
    public async Task MathMLElements_TakeTheirCssWidthHeightMinAndMax()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mspace id="a" width="10px" height="10px" style="width: 50px; height: 40px"/><mspace id="b" width="10px" height="10px" style="width: 2px; height: 1px"/>'
                + '<mspace id="c" width="30px" height="10px" style="max-width: 20px; min-height: 25px"/><mspace id="d" width="10px" height="10px" style="box-sizing: border-box; width: 30px; padding: 5px"/></math>';
            var r = ['a', 'b', 'c', 'd'].map(id => document.getElementById(id).getBoundingClientRect());
            Log.info(r.map(b => Math.round(b.width) + 'x' + Math.round(b.height)).join(' '));
            """);

        Assert.Equal(["50x40 2x1 20x25 30x20"], log);
    }

    [Fact]
    public async Task ASelectionOfAnMiLetter_SaysTheItalicLetterThatIsDrawn_AndARangeSaysItsData()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mi id="a">A</mi><mi id="b" mathvariant="normal">B</mi><mi id="c">AB</mi><mo id="d">+</mo></math>';
            function selected(id) {
                var range = document.createRange();
                range.selectNodeContents(document.getElementById(id));
                getSelection().removeAllRanges();
                getSelection().addRange(range);
                return [getSelection().toString(), range.toString()].join('/');
            }
            Log.info(['a', 'b', 'c', 'd'].map(selected).join(' '));
            """);

        Assert.Equal(["\U0001D434/A B/B AB/AB +/+"], log);
    }

    [Fact]
    public async Task AFramesStyleElementAndComputedStyle_AreReadThroughItsOwnWindow()
    {
        var log = await LogAsync("""
            var frame = document.createElement('iframe');
            document.body.appendChild(frame);
            var doc = frame.contentDocument;
            doc.open();
            doc.write('<!doctype html><html><head></head><body><math><mspace id="m"></mspace></math></body></html>');
            doc.close();
            var style = doc.createElement('style');
            style.textContent = 'math { color: rgb(0, 128, 0); }';
            doc.head.appendChild(style);
            Log.info(frame.contentWindow.getComputedStyle(doc.body.firstElementChild).color + ' ' + frame.contentWindow.getComputedStyle(doc.getElementById('m')).color);
            """);

        Assert.Equal(["rgb(0, 128, 0) rgb(0, 128, 0)"], log);
    }

    [Fact]
    public async Task AnAbsolutelyPositionedElementOfAFormula_SitsWhereItsOffsetsPutItInItsContainingBlock()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<div id="cb" style="position: absolute; left: 20px; top: 30px"><math><mrow><mi>x</mi><mspace id="s" style="position: absolute; left: 100px; top: 200px" width="5px" height="5px"></mspace></mrow></math></div>';
            var cb = document.getElementById('cb').getBoundingClientRect();
            var s = document.getElementById('s').getBoundingClientRect();
            Log.info((s.left - cb.left) + ' ' + (s.top - cb.top));
            """);

        Assert.Equal(["100 200"], log);
    }

    [Fact]
    public async Task AnAbsolutelyPositionedElementThatIsTheOnlyChild_IsSizedByWhatItHolds()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<div id="c" style="position: absolute; left: 0; top: 0"><math><mi id="a" style="position: absolute; top: 20px; left: 30px">x</mi></math></div><div style="position: absolute; left: 0; top: 0"><math><mrow id="b" style="position: absolute; top: 20px; left: 30px"><mi>x</mi><mn>2</mn></mrow></math></div>';
            var c = document.getElementById('c').getBoundingClientRect();
            var a = document.getElementById('a').getBoundingClientRect();
            var b = document.getElementById('b').getBoundingClientRect();
            Log.info((a.width > 0) + ' ' + (a.left - c.left) + ' ' + (a.top - c.top) + ' ' + (b.width > a.width));
            """);

        Assert.Equal(["true 30 20 true"], log);
    }

    [Fact]
    public async Task AnMrowOfSpaces_HoldsItsChildrenInItsRectangle()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mrow id="r"><mspace id="a" width="10px" height="5px" depth="15px" style="background: black"></mspace><mspace id="b" width="20px" height="30px" depth="10px" style="background: black"></mspace></mrow></math>';
            var r = document.getElementById('r').getBoundingClientRect();
            var a = document.getElementById('a').getBoundingClientRect();
            var b = document.getElementById('b').getBoundingClientRect();
            Log.info([a.left - r.left, b.left - r.left, a.top - r.top, b.top - r.top, r.width, r.height].join(' '));
            """);

        Assert.Equal(["0 10 25 0 30 45"], log);
    }

    [Fact]
    public async Task SelfClosingMathElementsInsertedAsMarkup_AreSiblings_NotNested()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mfrac id="f" style="padding: 0"></mfrac><mrow id="r"></mrow></math>';
            ['f', 'r'].forEach(function (id) {
                var element = document.getElementById(id);
                element.insertAdjacentHTML('beforeend', '<mspace width="10px" height="5px" depth="5px"/>');
                element.insertAdjacentHTML('beforeend', '<mspace width="20px" height="5px" depth="5px"/>');
                element.insertAdjacentHTML('beforeend', '<mspace width="30px" height="5px" depth="5px"/>');
            });
            var f = document.getElementById('f');
            var r = document.getElementById('r');
            Log.info(f.children.length + ' ' + r.children.length + ' ' + f.firstElementChild.children.length);
            Log.info(Math.round(f.getBoundingClientRect().width) + ' ' + Math.round(r.getBoundingClientRect().width));
            """);

        Assert.Equal(["3 3 0", "60 60"], log.Where(l => !l.StartsWith("<")).ToArray());
    }

    [Fact]
    public async Task AnInvalidFractionBuiltByScript_LaysOutLikeAnMrowBesideIt()
    {
        var log = await LogAsync("""
            var ns = 'http://www.w3.org/1998/Math/MathML';
            var container = document.createElement('div');
            document.body.appendChild(container);
            var math = document.createElementNS(ns, 'math');
            var element = document.createElementNS(ns, 'mfrac');
            element.setAttribute('style', 'padding: 0');
            var reference = document.createElementNS(ns, 'mrow');
            math.appendChild(element);
            math.appendChild(reference);
            for (var count = 0; count <= 5; count++) {
                var width = (count + 1) * 10;
                var height = (count + 1) * (count % 2 ? 15 : 5);
                var depth = (count + 1) * (count % 2 ? 5 : 15);
                [element, reference].forEach(function (el) {
                    el.insertAdjacentHTML('beforeend', '<mspace height="' + height + 'px" depth="' + depth + 'px" width="' + width + 'px" style="background: black"/>');
                });
                if (count == 3) container.appendChild(math.cloneNode(true));
            }
            var m = container.firstElementChild;
            var e = m.firstElementChild;
            var r = e.nextElementSibling;
            var eb = e.getBoundingClientRect(), rb = r.getBoundingClientRect();
            var out = [];
            for (var i = 0; i < e.children.length; i++) {
                out.push(Math.round(e.children[i].getBoundingClientRect().left - eb.left) + '/' + Math.round(r.children[i].getBoundingClientRect().left - rb.left));
            }
            Log.info(e.children.length + ' ' + out.join(' ') + ' ' + Math.round(eb.width) + ' ' + Math.round(rb.width));
            """);

        Assert.Equal(["4 0/0 10/10 30/30 60/60 100 100"], log);
    }

    [Fact]
    public async Task TheTypedOmAttributeStyleMap_ReadsAndWritesTheInlineStyle()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.style.color = 'rgb(0, 255, 0)';
            var map = t.attributeStyleMap;
            map.set('margin-left', CSS.px(10));
            Log.info(map.constructor.name + ' ' + map.get('color').toString() + ' ' + map.get('margin-left').value + map.get('margin-left').unit + ' ' + t.style.marginLeft + ' ' + map.has('color') + ' ' + map.get('nothing'));
            map.clear();
            Log.info('[' + t.style.color + ']');
            """);

        Assert.Equal(["StylePropertyMap rgb(0, 255, 0) 10px 10px true undefined", "[]"], log);
    }

    [Fact]
    public async Task ElementsFromAPoint_AreThoseWhoseBoxHoldsIt_TheDeepestFirst()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<div id="outer" style="position: absolute; left: 100px; top: 100px; width: 200px; height: 200px"><div id="inner" style="width: 50px; height: 50px"></div></div>';
            var outer = document.getElementById('outer').getBoundingClientRect();
            var hits = document.elementsFromPoint(outer.left + 10, outer.top + 10).map(function (e) { return e.id || e.tagName; });
            Log.info(hits.slice(0, 2).join(' ') + ' ' + document.elementFromPoint(outer.left + 150, outer.top + 150).id);
            """);

        Assert.Equal(["inner outer outer"], log);
    }

    [Fact]
    public async Task AStyleValueThePropertyDoesNotTake_IsDropped_AndCssSupportsSaysSo()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.style['math-depth'] = 'auto';
            t.style.color = 'red';
            t.style.color = 'not-a-color';
            t.style.setProperty('math-depth', 'add(1)');
            Log.info('[' + t.style.color + '][' + t.style.getPropertyValue('math-depth') + '] ' + CSS.supports('color', 'red') + ' ' + CSS.supports('color', 'nonsense') + ' ' + CSS.supports('(math-depth: auto)') + ' ' + CSS.supports('--x', 'anything'));
            """);

        Assert.Equal(["[red][add(1)] true false false true"], log);
    }

    [Fact]
    public async Task AnMtdHoldingAnEmbellishedOperator_HasTheWidthOfIt()
    {
        var log = await LogAsync("""
            var t = document.getElementById('t');
            t.innerHTML = '<math><mtable><mtr><mtd id="d"><mfrac id="f"><mo lspace="100px" rspace="100px">X</mo><mo lspace="100px" rspace="100px">X</mo></mfrac></mtd></mtr></mtable></math>';
            Log.info(document.getElementById('d').getBoundingClientRect().width >= 200);
            """);

        Assert.Equal(["true"], log);
    }
}
