namespace PeachBrackets.Scripting.Tests;

/// <summary>
/// What a script reads of the layout after it changed the document is what a layout of the changed document gives when nothing was laid out before, whichever way the engine gets there: by
/// applying the change to the boxes that are there or by making them again. Each scenario changes a document in a way some rule or shape of the document makes
/// hard to follow (a <c>:has()</c> rule, a shadow tree, an inline, a multi-column container, an animation, new style sheets) and compares the geometry the script
/// reads with that of a run that lays the document out only after the change.
/// </summary>
public class IncrementalLayoutEquivalenceTests
{
    private const string Reading = """
        var out = [];
        document.querySelectorAll('[id]').forEach(function (e) {
            var r = e.getBoundingClientRect();
            out.push(e.id + ' ' + [r.left, r.top, r.width, r.height].map(function (v) { return Math.round(v * 100) / 100; }).join(','));
        });
        out.sort();
        Log.info(out.join(' | '));
        """;

    private static async Task<string> GeometryAsync(string head, string body, string script, bool animated = false)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1)
        };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body + "<script>" + script + "</script>", head), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return Assert.Single(logger.Texts);
    }

    // In one run the document is laid out before the script changes it, so the change is applied to boxes that are there; in the other nothing is laid out until the change is made.
    private static async Task AssertSameAsFreshLayoutAsync(string head, string before, string mutation, bool animated = false)
    {
        var changed = await GeometryAsync(head, before, "document.body.offsetHeight;\n" + mutation + "\n" + Reading, animated);
        var fresh = await GeometryAsync(head, before, mutation + "\n" + Reading, animated);

        Assert.Equal(fresh, changed);
    }

    public static TheoryData<string, string, string, string> Scenarios() => new()
    {
        {
            "a text change under a :has() rule",
            "<style>.w:has(.m) { padding-left: 10px } p { margin: 0 }</style>",
            "<div class=w id=w><span class=m id=m>x</span></div><p id=p>one</p>",
            "document.getElementById('p').textContent = 'two words here and a good deal more to make it wrap around the narrow page of the document';"
        },
        {
            "a class change under a :has() rule",
            "<style>.w:has(.on) { padding-left: 30px }</style>",
            "<div class=w id=w><span id=m>x</span></div>",
            "document.getElementById('m').className = 'on';"
        },
        {
            "a change to a style attribute that a rule reads",
            "<style>[style*=\"wide\"] { padding-left: 25px } div { margin: 0 }</style>",
            "<div id=a>one</div><div id=b>two</div>",
            "document.getElementById('b').setAttribute('style', '--k: wide');"
        },
        {
            "text added inside an inline",
            "<style>p { margin: 0 }</style>",
            "<p id=p>before <span id=s>one</span> after</p>",
            "document.getElementById('s').textContent = 'a much longer piece of inline text that has to wrap onto another line of the page';"
        },
        {
            "children added to an inline",
            "<style>p { margin: 0 }</style>",
            "<p id=p>before <span id=s>one</span> after</p>",
            "var b = document.createElement('b'); b.id = 'nb'; b.textContent = ' bold words'; document.getElementById('s').appendChild(b);"
        },
        {
            "text changed inside a multi-column container",
            "<style>#c { columns: 2; column-gap: 10px } p { margin: 0 }</style>",
            "<div id=c><p id=a>one two three</p><p id=b>four five six</p></div>",
            "document.getElementById('b').textContent = 'a longer paragraph of text for the second column of the container to hold when it wraps';"
        },
        {
            "an element added to a multi-column container",
            "<style>#c { columns: 2; column-gap: 10px } p { margin: 0 }</style>",
            "<div id=c><p id=a>one two three</p></div>",
            "var p = document.createElement('p'); p.id = 'n'; p.textContent = 'new paragraph'; document.getElementById('c').appendChild(p);"
        },
        {
            "text changed in a block whose rule reads the container query",
            "<style>#w { container-type: inline-size } @container (min-width: 100px) { #t { padding-left: 20px } } p { margin: 0 }</style>",
            "<div id=w><p id=t>one</p></div>",
            "document.getElementById('t').textContent = 'a longer text that wraps because the block is only so wide for it on the page';"
        },
        {
            "text changed in a display none element",
            "<style>#n { display: none } p { margin: 0 }</style>",
            "<div id=n>hidden</div><p id=p>shown</p>",
            "document.getElementById('n').textContent = 'still hidden';"
        },
        {
            "text changed in an element that holds a shadow tree",
            "<style>p { margin: 0 }</style>",
            "<div id=h><b id=l>light</b></div><p id=p>after</p>",
            "var h = document.getElementById('h'); var s = h.attachShadow({ mode: 'open' }); s.innerHTML = '<i id=in>shadow</i><slot></slot>'; document.getElementById('l').textContent = 'light words that are many more than before';"
        },
        {
            "an attribute changed on an element in a shadow tree",
            "<style>p { margin: 0 }</style>",
            "<div id=h></div><p id=p>after</p>",
            "var h = document.getElementById('h'); var s = h.attachShadow({ mode: 'open' }); s.innerHTML = '<i id=in style=\"display:block\">shadow</i>'; s.getElementById('in').setAttribute('style', 'display:block;height:40px');"
        },
        {
            "text changed in an animated document",
            "<style>@keyframes k { to { opacity: .5 } } #a { animation: k 1s linear infinite } p { margin: 0 }</style>",
            "<div id=a>moving</div><p id=p>one</p>",
            "document.getElementById('p').textContent = 'two words here and a lot more to make this paragraph wrap around the page width';"
        },
        {
            "more than five thousand elements made again",
            "<style>p { margin: 0 } i { display: inline-block; width: 1px; height: 1px }</style>",
            "<div id=d><p id=p>x</p></div>",
            "var d = document.getElementById('d'); var html = ''; for (var i = 0; i < 5100; i++) html += '<i></i>'; d.innerHTML = html + '<p id=p>x</p>';"
        },
        {
            "the root element's attribute changed",
            "<style>html[lang=fr] body { padding-left: 15px } p { margin: 0 }</style>",
            "<p id=p>one</p>",
            "document.documentElement.setAttribute('lang', 'fr');"
        },
        {
            "a class change on an inline element in a paragraph",
            "<style>.big { font-size: 30px } p { margin: 0 }</style>",
            "<p id=p>text <span id=s>inline</span> more</p>",
            "document.getElementById('s').className = 'big';"
        },
        {
            "a class change when a rule uses a sibling combinator",
            "<style>.a + div { margin-top: 20px } div { margin-bottom: 0 }</style>",
            "<div id=a>one</div><div id=b>two</div><div id=c>three</div>",
            "document.getElementById('a').className = 'a';"
        },
        {
            "a style sheet added",
            "<style>p { margin: 0 }</style>",
            "<p id=p>one</p><p id=q>two</p>",
            "var s = document.createElement('style'); s.textContent = '#q { padding-left: 33px; height: 50px }'; document.head.appendChild(s);"
        },
        {
            "a style sheet text changed",
            "<style id=st>p { margin: 0 }</style>",
            "<p id=p>one</p><p id=q>two</p>",
            "document.getElementById('st').textContent = 'p { margin: 0 } #q { padding-left: 21px; height: 44px }';"
        },
        {
            "a style sheet taken out",
            "<style>p { margin: 0 }</style><style id=gone>#q { padding-left: 21px; height: 44px }</style>",
            "<p id=p>one</p><p id=q>two</p>",
            "document.getElementById('gone').remove();"
        },
        {
            "a style sheet's media attribute changed",
            "<style>p { margin: 0 }</style><style id=m media=\"print\">#q { padding-left: 21px; height: 44px }</style>",
            "<p id=p>one</p><p id=q>two</p>",
            "document.getElementById('m').setAttribute('media', 'screen');"
        },
        {
            "a style sheet's media attribute removed",
            "<style>p { margin: 0 }</style><style id=m media=\"print\">#q { padding-left: 21px; height: 44px }</style>",
            "<p id=p>one</p><p id=q>two</p>",
            "document.getElementById('m').removeAttribute('media');"
        },
        {
            "a style sheet added that styles pseudo-elements",
            "<style>p { margin: 0 }</style>",
            "<p id=p>one</p>",
            "var s = document.createElement('style'); s.textContent = '#p::before { content: \"wide before \"; display: block; height: 20px }'; document.head.appendChild(s);"
        },
        {
            "a style sheet added in a document with a shadow tree",
            "<style>p { margin: 0 }</style>",
            "<div id=h></div><p id=q>one</p>",
            "var s0 = document.getElementById('h').attachShadow({ mode: 'open' }); s0.innerHTML = '<b id=in>shadow</b>'; var s = document.createElement('style'); s.textContent = '#q { height: 60px }'; document.head.appendChild(s);"
        },
        {
            "an attribute changed on foreign content",
            "<style>p { margin: 0 }</style>",
            "<svg id=g width=100 height=20><rect id=r width=10 height=10 /></svg><p id=p>one</p>",
            "document.getElementById('g').setAttribute('height', '60');"
        },
        {
            "list items made again outside a list",
            "<style>li { display: block; margin: 0 } p { margin: 0 }</style>",
            "<div id=d><p id=p>one</p></div>",
            "document.getElementById('d').innerHTML = '<li id=l>item</li><p id=p>one</p>';"
        },
        {
            "a table cell's content made again",
            "<style>td { padding: 0 } table { border-spacing: 0 }</style>",
            "<table id=t><tr><td id=c>one</td><td id=d>two</td></tr></table>",
            "document.getElementById('c').innerHTML = 'one<br>and<br>more lines';"
        },
        {
            "a graphic and a media element made again inside a block",
            "<style>p { margin: 0 }</style>",
            "<div id=d><p id=p>one</p></div>",
            "document.getElementById('d').innerHTML = '<svg id=g width=30 height=30><circle r=5 cx=10 cy=10 /></svg><p id=p>one</p><img id=i width=20 height=20 alt=x>';"
        },
        {
            "a custom element and an unknown element made again inside a block",
            "<style>p { margin: 0 } x-card { display: block }</style>",
            "<div id=d><p id=p>one</p></div>",
            "document.getElementById('d').innerHTML = '<x-card id=k>card</x-card><p id=p>one</p>';"
        },
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task WhatAScriptReadsAfterAChange_IsWhatAFreshLayoutOfTheChangedDocumentGives(string name, string head, string before, string mutation)
    {
        Assert.NotEmpty(name);
        await AssertSameAsFreshLayoutAsync(head, before, mutation, animated: name.Contains("animated", StringComparison.Ordinal));
    }
}
