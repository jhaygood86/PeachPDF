namespace PeachBrackets.Scripting.Tests;

/// <summary>What a script sees of shadow trees at their edges: serializing them, what a slot holds when it is empty or assigned by script, and the errors attachShadow gives.</summary>
public class ShadowTreeScriptGapTests
{
    private static async Task<List<string>> LogAsync(string body, string script)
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
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body + "<script>" + script + "</script>"), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task GetHtml_WritesTheShadowRootsItIsAskedFor_WithTheOptionsTheyWereMadeWith()
    {
        var log = await LogAsync("<div id='h'></div><div id='c'></div>", """
            var host = document.getElementById('h');
            var root = host.attachShadow({ mode: 'open', delegatesFocus: true, serializable: true, clonable: true, slotAssignment: 'manual' });
            root.innerHTML = '<slot></slot>';
            var closed = document.getElementById('c').attachShadow({ mode: 'closed' });
            closed.innerHTML = '<b>x</b>';
            Log.info('none:' + host.getHTML());
            Log.info('serializable:' + host.getHTML({ serializableShadowRoots: true }));
            Log.info('listed:' + host.getHTML({ shadowRoots: [host, root] }));
            Log.info('closed-unlisted:' + document.getElementById('c').getHTML({ serializableShadowRoots: true }));
            Log.info('closed-listed:' + document.getElementById('c').getHTML({ shadowRoots: [closed] }));
            Log.info('root:' + root.getHTML());
            Log.info([root.mode, root.delegatesFocus, root.clonable, root.serializable, root.slotAssignment, closed.mode, closed.slotAssignment].join(' '));
            """);

        const string Template = "<template shadowrootmode=\"open\" shadowrootdelegatesfocus=\"\" shadowrootserializable=\"\" shadowrootclonable=\"\" shadowrootslotassignment=\"manual\"><slot></slot></template>";
        Assert.Equal(
        [
            "none:",
            "serializable:" + Template,
            "listed:" + Template,
            "closed-unlisted:",
            "closed-listed:<template shadowrootmode=\"closed\"><b>x</b></template>",
            "root:<slot></slot>",
            "open true true true manual closed named",
        ], log);
    }

    [Fact]
    public async Task AttachShadow_RefusesWhatCannotHostAShadowRoot_AndWhatItDoesNotUnderstand()
    {
        var log = await LogAsync("<svg id='s'><circle id='c' r='1'/></svg><math id='m'><mi id='i'>x</mi></math><div id='h'></div>", """
            function name(f) { try { f(); return 'none'; } catch (e) { return e.name; } }
            var svg = 'http://www.w3.org/2000/svg';
            var host = document.getElementById('h');
            Log.info([
              name(function () { document.getElementById('s').attachShadow({ mode: 'open' }); }),
              name(function () { document.getElementById('c').attachShadow({ mode: 'open' }); }),
              name(function () { document.getElementById('m').attachShadow({ mode: 'open' }); }),
              name(function () { document.getElementById('i').attachShadow({ mode: 'open' }); }),
              name(function () { document.createElementNS(svg, 'g').attachShadow({ mode: 'open' }); }),
              name(function () { host.attachShadow({ mode: 'sideways' }); }),
              name(function () { host.attachShadow({ mode: 'open', slotAssignment: 'sometimes' }); }),
              name(function () { host.attachShadow(); }),
              name(function () { host.attachShadow({ mode: 'open' }); }),
              name(function () { host.attachShadow({ mode: 'open' }); }),
            ].join(' '));
            """);

        Assert.Equal(
            ["NotSupportedError NotSupportedError NotSupportedError NotSupportedError NotSupportedError TypeError TypeError TypeError none NotSupportedError"],
            log);
    }

    [Fact]
    public async Task AnEmptySlot_HasItsFallbackContentWhenFlattened_AndASlotOfAnOuterTreeIsReplacedByWhatItHolds()
    {
        var log = await LogAsync("<div id='a'><i id='lc'>light</i></div>", """
            var a = document.getElementById('a');
            var rootA = a.attachShadow({ mode: 'open' });
            rootA.innerHTML = '<div id="B"><slot id="aslot"></slot></div><p id="p"><slot id="empty"><b id="fb">fallback</b></slot></p>';
            var empty = rootA.getElementById('empty');
            var B = rootA.getElementById('B');
            var rootB = B.attachShadow({ mode: 'open' });
            rootB.innerHTML = '<slot id="bslot"></slot>';
            var bslot = rootB.getElementById('bslot');
            var aslot = rootA.getElementById('aslot');
            Log.info([empty.assignedNodes().length, empty.assignedNodes({ flatten: true }).length, empty.assignedElements({ flatten: true })[0].id].join(' '));
            Log.info([bslot.assignedNodes().map(function (n) { return n.id; }).join(','), bslot.assignedNodes({ flatten: true }).map(function (n) { return n.id; }).join(','),
                      aslot.assignedNodes().map(function (n) { return n.id; }).join(',')].join(' '));
            // A text node is no slot, so it has nothing assigned.
            Log.info(bslot.assignedNodes.call(document.createTextNode('t')).length);
            """);

        Assert.Equal(["0 1 fb", "aslot lc lc", "0"], log);
    }

    [Fact]
    public async Task SlotAssign_PutsEachNodeInOneSlot_AndDoesNothingWhenSlotsAreNamed()
    {
        var log = await LogAsync("<div id='h'><span id='c1'>1</span><span id='c2'>2</span></div><div id='n'><span id='nc'>n</span></div>", """
            function ids(slot) { return slot.assignedNodes().map(function (x) { return x.id; }).join(','); }
            var root = document.getElementById('h').attachShadow({ mode: 'open', slotAssignment: 'manual' });
            root.innerHTML = '<slot id="a"></slot><slot id="b"></slot>';
            var a = root.getElementById('a'), b = root.getElementById('b');
            var c1 = document.getElementById('c1'), c2 = document.getElementById('c2');
            a.assign(c1, c2, document.body);
            var first = ids(a) + '|' + ids(b);
            b.assign(c1);
            Log.info(first + ' ' + ids(a) + '|' + ids(b) + ' ' + c1.assignedSlot.id + ' ' + c2.assignedSlot.id);

            var named = document.getElementById('n').attachShadow({ mode: 'open' });
            named.innerHTML = '<slot id="s"></slot>';
            var s = named.getElementById('s');
            s.assign(document.getElementById('nc'));
            Log.info(ids(s));

            var closed = document.createElement('div');
            closed.innerHTML = '<span id="k">k</span>';
            document.body.appendChild(closed);
            closed.attachShadow({ mode: 'closed' }).innerHTML = '<slot></slot>';
            Log.info(String(document.getElementById('k').assignedSlot));
            """);

        Assert.Equal(["c1,c2| c2|c1 b a", "nc", "null"], log);
    }

    [Fact]
    public async Task ADeclarativeShadowRoot_IsTakenByTheFirstAttachShadowOfItsMode_AndEmptied()
    {
        var log = await LogAsync("<div id='box'></div>", """
            function name(f) { try { f(); return 'none'; } catch (e) { return e.name; } }
            var box = document.getElementById('box');
            box.setHTMLUnsafe('<div id="x"><template shadowrootmode="open"><p>old</p></template></div><div id="y"><template shadowrootmode="open"><p>old</p></template></div>');
            var x = document.getElementById('x'), y = document.getElementById('y');
            Log.info(x.shadowRoot.innerHTML);
            var root = x.attachShadow({ mode: 'open', clonable: true, delegatesFocus: true, serializable: true, slotAssignment: 'manual' });
            Log.info([root === x.shadowRoot, JSON.stringify(root.innerHTML), root.clonable, root.delegatesFocus, root.serializable, root.slotAssignment].join(' '));
            Log.info(name(function () { y.attachShadow({ mode: 'closed' }); }));
            Log.info(name(function () { x.attachShadow({ mode: 'open' }); }));
            Log.info(name(function () { root.cloneNode(true); }));
            """);

        Assert.Equal(["<p>old</p>", "true \"\" true true true manual", "NotSupportedError", "NotSupportedError", "NotSupportedError"], log);
    }

    [Fact]
    public async Task AChangeThatIsNotAboutSlots_SignalsNoSlotChange_AndAChangeToWhatIsAssignedDoes()
    {
        var log = await LogAsync("<div id='h'><span id='c'>c</span></div>", """
            var host = document.getElementById('h');
            var root = host.attachShadow({ mode: 'open' });
            root.innerHTML = '<slot id="s"></slot>';
            var slot = root.getElementById('s');
            var changes = 0;
            slot.addEventListener('slotchange', function () { changes++; });
            function settle() { return Promise.resolve().then(function () { return Promise.resolve(); }); }
            // Putting the slot into the tree assigned the child to it: the first slotchange.
            settle().then(function () {
              var first = changes;
              host.setAttribute('title', 'unrelated');
              host.firstChild.textContent = 'changed';
              return settle().then(function () { return first; });
            }).then(function (first) {
              var unrelated = changes;
              document.getElementById('c').setAttribute('slot', 'elsewhere');
              return settle().then(function () { Log.info(first + ' ' + unrelated + ' ' + changes); });
            });
            """);

        Assert.Equal(["1 1 2"], log);
    }

    [Fact]
    public async Task AnEventThroughASlotAssignedToAnotherSlot_PassesThroughBothOfThem()
    {
        var log = await LogAsync("<div id='a'><i id='lc'>light</i></div>", """
            var a = document.getElementById('a');
            var rootA = a.attachShadow({ mode: 'open' });
            rootA.innerHTML = '<div id="B"><slot id="aslot"></slot></div>';
            var B = rootA.getElementById('B');
            var rootB = B.attachShadow({ mode: 'open' });
            rootB.innerHTML = '<slot id="bslot"></slot>';
            function label(n) {
              if (n === document) return 'doc';
              if (n === window) return 'win';
              if (n === rootA) return 'rootA';
              if (n === rootB) return 'rootB';
              return n.id || n.localName;
            }
            document.addEventListener('probe', function (e) { Log.info(e.composedPath().map(label).join('>')); });
            document.getElementById('lc').dispatchEvent(new Event('probe', { bubbles: true, composed: true }));
            """);

        Assert.Equal(["lc>aslot>bslot>rootB>B>rootA>a>body>html>doc>win"], log);
    }

    [Fact]
    public async Task AnEventAcrossAClosedShadowTree_HidesWhatIsInsideItFromOutsideListeners()
    {
        var log = await LogAsync("<div id='h'><span id='c'>c</span></div>", """
            var host = document.getElementById('h');
            var root = host.attachShadow({ mode: 'closed' });
            root.innerHTML = '<div id="wrap"><slot id="s"></slot></div>';
            var slot = root.getElementById('s');
            var names = new Map();
            function label(n) {
              if (n === document) return 'doc';
              if (n === window) return 'win';
              if (n === root) return 'root';
              return n.id || n.localName;
            }
            var seen = [];
            function listen(target, tag) {
              target.addEventListener('probe', function (e) { seen.push(tag + '=' + e.composedPath().map(label).join('>')); });
            }
            listen(document.getElementById('c'), 'c');
            listen(slot, 'slot');
            listen(root, 'root');
            listen(host, 'host');
            listen(document, 'doc');
            document.getElementById('c').dispatchEvent(new Event('probe', { bubbles: true, composed: true }));
            Log.info(seen.join('\n'));
            """);

        Assert.Equal(
            "c=c>h>body>html>doc>win\n"
            + "slot=c>s>wrap>root>h>body>html>doc>win\n"
            + "root=c>s>wrap>root>h>body>html>doc>win\n"
            + "host=c>h>body>html>doc>win\n"
            + "doc=c>h>body>html>doc>win",
            Assert.Single(log).Replace("\r", string.Empty));
    }

    [Fact]
    public async Task ARelatedTargetInsideAShadowTree_IsSeenAsTheHostFromOutside_AndAsItselfFromInside()
    {
        var log = await LogAsync("<div id='h'></div><p id='out'>o</p>", """
            var host = document.getElementById('h');
            var root = host.attachShadow({ mode: 'open' });
            root.innerHTML = '<i id="a">a</i><b id="b">b</b>';
            var a = root.getElementById('a'), b = root.getElementById('b');
            var out = document.getElementById('out');
            var seen = [];
            out.addEventListener('probe', function (e) { seen.push('out sees ' + (e.relatedTarget === host ? 'host' : String(e.relatedTarget && e.relatedTarget.id))); });
            a.addEventListener('probe', function (e) { seen.push('a sees ' + (e.relatedTarget === b ? 'b' : String(e.relatedTarget && e.relatedTarget.id))); });
            out.dispatchEvent(new MouseEvent('probe', { relatedTarget: a, bubbles: true, composed: true }));
            a.dispatchEvent(new MouseEvent('probe', { relatedTarget: b, bubbles: true, composed: true }));
            Log.info(seen.join('; '));
            """);

        Assert.Equal(["out sees host; a sees b"], log);
    }
}
