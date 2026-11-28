using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>Shadow DOM as a script sees it: attachShadow, ShadowRoot, slots and what is assigned to them, and the shadow tree being what is laid out.</summary>
public class ShadowDomTests
{
    private static async Task<(HtmlDocument Document, CollectingLogger Logger)> LoadAsync(string body)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (document, logger);
    }

    private static async Task<List<string>> LogAsync(string body)
    {
        var (document, logger) = await LoadAsync(body);
        using (document)
            return logger.Texts;
    }

    [Fact]
    public async Task AttachShadow_GivesAShadowRoot_ThatIsAFragmentOfItsOwnKind()
    {
        var log = await LogAsync("""
            <div id=h></div>
            <script>
            var root = document.getElementById('h').attachShadow({ mode: 'open' });
            Log.info([root instanceof ShadowRoot, root instanceof DocumentFragment, root.nodeType, root.nodeName, root.mode, root.host === document.getElementById('h'),
                root.delegatesFocus, root.slotAssignment, root.clonable, root.serializable, root.parentNode === null, root.isConnected].join('|'));
            Log.info(document.getElementById('h').shadowRoot === root);
            </script>
            """);

        Assert.Equal(["true|true|11|#document-fragment|open|true|false|named|false|false|true|true", "true"], log);
    }

    [Fact]
    public async Task AClosedShadowRoot_IsNotReachableThroughTheHost()
    {
        var log = await LogAsync("""
            <div id=h></div>
            <script>
            var h = document.getElementById('h');
            var root = h.attachShadow({ mode: 'closed', delegatesFocus: true, clonable: true, serializable: true, slotAssignment: 'manual' });
            Log.info([h.shadowRoot, root.mode, root.delegatesFocus, root.clonable, root.serializable, root.slotAssignment].join('|'));
            </script>
            """);

        Assert.Equal(["|closed|true|true|true|manual"], log);
    }

    [Fact]
    public async Task AttachShadow_ThrowsForABadInit_ABadHost_AndAHostThatHasOne()
    {
        var log = await LogAsync("""
            <div id=h></div><a id=a></a>
            <script>
            function tryIt(f) { try { f(); return 'ok'; } catch (e) { return e.name || e.constructor.name; } }
            var h = document.getElementById('h');
            Log.info(tryIt(function () { h.attachShadow(); }));
            Log.info(tryIt(function () { h.attachShadow({}); }));
            Log.info(tryIt(function () { h.attachShadow({ mode: 'bogus' }); }));
            Log.info(tryIt(function () { document.getElementById('a').attachShadow({ mode: 'open' }); }));
            Log.info(tryIt(function () { h.attachShadow({ mode: 'open' }); }));
            Log.info(tryIt(function () { h.attachShadow({ mode: 'open' }); }));
            Log.info(tryIt(function () { document.createElement('my-element').attachShadow({ mode: 'open' }); }));
            </script>
            """);

        Assert.Equal(["TypeError", "TypeError", "TypeError", "NotSupportedError", "ok", "NotSupportedError", "ok"], log);
    }

    [Fact]
    public async Task TheShadowTree_IsInTheDocumentsEyes_OnlyThroughTheHost()
    {
        var log = await LogAsync("""
            <div id=h><b id=light></b></div>
            <script>
            var h = document.getElementById('h');
            var root = h.attachShadow({ mode: 'open' });
            root.innerHTML = '<i id=inner></i><slot id=s></slot>';
            Log.info([document.getElementById('inner'), document.querySelector('i'), root.getElementById('inner').localName, root.querySelector('i').localName, root.getElementById('light')].join('|'));
            var inner = root.getElementById('inner');
            Log.info([inner.getRootNode() === root, inner.getRootNode({ composed: true }) === document, inner.isConnected, inner.parentNode === root, h.contains(inner), root.contains(inner)].join('|'));
            Log.info([h.childNodes.length, h.innerHTML, root.childNodes.length, root.children.length].join('|'));
            </script>
            """);

        Assert.Equal(["||i|i|", "true|true|true|true|false|true", "1|<b id=\"light\"></b>|2|2"], log);
    }

    [Fact]
    public async Task ANodeAHostHasAsAChild_IsAssignedToTheSlotThatNamesIt()
    {
        var log = await LogAsync("""
            <div id=h><i slot=x id=a></i><b id=b></b>text<u slot=none id=c></u></div>
            <script>
            var h = document.getElementById('h');
            var root = h.attachShadow({ mode: 'open' });
            root.innerHTML = '<slot name=x id=sx></slot><slot id=sd><p id=fallback></p></slot>';
            var sx = root.getElementById('sx'), sd = root.getElementById('sd');
            function ids(list) { return Array.prototype.map.call(list, function (n) { return n.id || n.nodeName; }).join(','); }
            Log.info(ids(sx.assignedNodes()));
            Log.info(ids(sd.assignedNodes()));
            Log.info(ids(sd.assignedElements()));
            Log.info([document.getElementById('a').assignedSlot === sx, document.getElementById('b').assignedSlot === sd, String(document.getElementById('c').assignedSlot), sx.name, sd.name === ''].join('|'));
            Log.info(ids(sd.assignedNodes({ flatten: true })));
            </script>
            """);

        Assert.Equal(["a", "b,#text", "b", "true|true|null|x|true", "b,#text"], log);
    }

    [Fact]
    public async Task ASlotWithNothingAssigned_FlattensToItsFallbackContent_AndASlotInASlotToWhatItHas()
    {
        var log = await LogAsync("""
            <div id=outer><i id=light></i></div>
            <script>
            var outer = document.getElementById('outer');
            var outerRoot = outer.attachShadow({ mode: 'open' });
            outerRoot.innerHTML = '<div id=inner><slot id=o></slot></div>';
            var inner = outerRoot.getElementById('inner');
            var innerRoot = inner.attachShadow({ mode: 'open' });
            innerRoot.innerHTML = '<slot id=i><span id=fallback></span></slot>';
            var o = outerRoot.getElementById('o'), i = innerRoot.getElementById('i');
            function ids(list) { return Array.prototype.map.call(list, function (n) { return n.id; }).join(','); }
            Log.info(ids(i.assignedNodes()) + '|' + ids(i.assignedNodes({ flatten: true })));
            Log.info(ids(o.assignedNodes()));
            </script>
            """);

        // The slot of the outer tree is a light child of the inner host, so the inner slot takes it, and flattened it is what the outer slot holds.
        Assert.Equal(["o|light", "light"], log);
    }

    [Fact]
    public async Task SetHtmlUnsafe_MakesDeclarativeShadowRoots_AndInnerHtmlDoesNot()
    {
        var log = await LogAsync("""
            <div id=a></div><div id=b></div>
            <script>
            var markup = '<span id=h><template shadowrootmode=open><i>shadow</i></template>light</span>';
            document.getElementById('a').setHTMLUnsafe(markup);
            document.getElementById('b').innerHTML = markup;
            var a = document.querySelector('#a #h'), b = document.querySelector('#b #h');
            Log.info([a.shadowRoot && a.shadowRoot.mode, a.childNodes.length, a.shadowRoot.innerHTML].join('|'));
            Log.info([b.shadowRoot, b.childNodes.length, b.firstChild.localName].join('|'));
            </script>
            """);

        Assert.Equal(["open|1|<i>shadow</i>", "|2|template"], log);
    }

    [Fact]
    public async Task AShadowRootCannotBeInsertedAsAChild()
    {
        var log = await LogAsync("""
            <div id=h></div>
            <script>
            var root = document.getElementById('h').attachShadow({ mode: 'open' });
            try { document.body.appendChild(root); Log.info('ok'); } catch (e) { Log.info(e.name); }
            </script>
            """);

        Assert.Equal(["HierarchyRequestError"], log);
    }

    [Fact]
    public async Task TheShadowTreeAScriptMade_IsWhatTheDocumentShows()
    {
        var (scripted, _) = await LoadAsync("""
            <div><span id=h>light</span></div>
            <script>
            var root = document.getElementById('h').attachShadow({ mode: 'open' });
            root.innerHTML = '<p style="margin:0">shadow <slot></slot></p>';
            </script>
            """);
        var (declared, _) = await LoadAsync("""
            <div><span id=h><template shadowrootmode=open><p style="margin:0">shadow <slot></slot></p></template>light</span></div>
            """);
        using (scripted)
        using (declared)
        {
            var context = await TestDocument.NewContextAsync();
            var a = await TestDocument.PaintAsync(context, scripted);
            var b = await TestDocument.PaintAsync(context, declared);
            Assert.True(a.ToPixelBuffer().PremultipliedRgba.Span.SequenceEqual(b.ToPixelBuffer().PremultipliedRgba.Span));
            Assert.Contains(a.ToPixelBuffer().PremultipliedRgba.ToArray(), value => value != 255);
        }
    }

    [Fact]
    public async Task ElementsOfAShadowTree_HaveOrdinalsInShadowIncludingOrder()
    {
        // A script reads layout of an element in a shadow tree: its ordinal is the engine's, so the answer is about that element.
        var log = await LogAsync("""
            <div id=h style="margin:0"><b id=light style="display:block;height:10px"></b></div>
            <script>
            var root = document.getElementById('h').attachShadow({ mode: 'open' });
            root.innerHTML = '<p id=p style="margin:0;height:30px"></p><slot></slot>';
            var p = root.getElementById('p'), light = document.getElementById('light');
            Log.info([Math.round(p.getBoundingClientRect().height), Math.round(light.getBoundingClientRect().height), Math.round(light.getBoundingClientRect().top - p.getBoundingClientRect().top), Math.round(document.getElementById('h').getBoundingClientRect().height)].join('|'));
            </script>
            """);

        Assert.Equal(["30|10|30|40"], log);
    }

    [Fact]
    public async Task AnEventThatIsNotComposed_StaysInItsShadowTree_AndOneThatIs_IsRetargetedToTheHost()
    {
        var log = await LogAsync("""
            <div id=h></div>
            <script>
            var h = document.getElementById('h');
            var root = h.attachShadow({ mode: 'open' });
            root.innerHTML = '<p id=inner></p>';
            var inner = root.getElementById('inner');
            function name(n) { return n === document ? 'document' : n === root ? 'root' : n.id || n.nodeName; }
            ['inner', 'root', 'h', 'document'].forEach(function (id) {
                var node = { inner: inner, root: root, h: h, document: document }[id];
                node.addEventListener('ping', function (e) { Log.info(id + ' sees ' + name(e.target) + ' at phase ' + e.eventPhase); });
            });
            inner.dispatchEvent(new Event('ping', { bubbles: true }));
            Log.info('--');
            inner.dispatchEvent(new Event('ping', { bubbles: true, composed: true }));
            </script>
            """);

        Assert.Equal(
        [
            "inner sees inner at phase 2", "root sees inner at phase 3", "--",
            "inner sees inner at phase 2", "root sees inner at phase 3", "h sees h at phase 2", "document sees h at phase 3",
        ],
            log);
    }

    [Fact]
    public async Task ComposedPath_ShowsOpenTrees_AndHidesTheInsideOfClosedOnes()
    {
        var log = await LogAsync("""
            <div id=open></div><div id=closed></div>
            <script>
            function make(id, mode) {
                var host = document.getElementById(id);
                var root = host.attachShadow({ mode: mode });
                root.innerHTML = '<b id=in></b>';
                return { host: host, root: root, inner: root.getElementById('in') };
            }
            function label(n) { return n === document ? 'document' : n === window ? 'window' : n.nodeType === 11 ? 'root' : n.id || n.nodeName; }
            var o = make('open', 'open'), c = make('closed', 'closed');
            var seen;
            document.addEventListener('x', function (e) { seen = e.composedPath().map(label).join(','); });
            o.inner.dispatchEvent(new Event('x', { bubbles: true, composed: true }));
            Log.info(seen);
            c.inner.dispatchEvent(new Event('x', { bubbles: true, composed: true }));
            Log.info(seen);
            var e = new Event('y');
            Log.info(e.composedPath().length);
            </script>
            """);

        Assert.Equal(["in,root,open,BODY,HTML,document,window", "closed,BODY,HTML,document,window", "0"], log);
    }

    [Fact]
    public async Task ANodeAssignedToASlot_GetsTheEvent_ThroughItsSlotAndTheShadowTree()
    {
        var log = await LogAsync("""
            <div id=h><i id=light></i></div>
            <script>
            var h = document.getElementById('h');
            var root = h.attachShadow({ mode: 'open' });
            root.innerHTML = '<p id=p><slot id=s></slot></p>';
            function label(n) { return n === document ? 'document' : n === window ? 'window' : n.nodeType === 11 ? 'root' : n.id || n.nodeName; }
            var path;
            h.addEventListener('click', function (e) { path = e.composedPath().map(label).join(','); });
            document.getElementById('light').dispatchEvent(new Event('click', { bubbles: true }));
            Log.info(path);
            </script>
            """);

        Assert.Equal(["light,s,p,root,h,BODY,HTML,document,window"], log);
    }

    [Fact]
    public async Task AtTheTarget_CaptureListenersRunBeforeTheOthers()
    {
        var log = await LogAsync("""
            <div id=t></div>
            <script>
            var t = document.getElementById('t');
            t.addEventListener('e', function () { Log.info('bubble'); });
            t.addEventListener('e', function () { Log.info('capture'); }, true);
            t.dispatchEvent(new Event('e'));
            </script>
            """);

        Assert.Equal(["capture", "bubble"], log);
    }
}
