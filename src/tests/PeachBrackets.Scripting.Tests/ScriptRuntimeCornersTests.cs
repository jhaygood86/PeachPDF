namespace PeachBrackets.Scripting.Tests;

/// <summary>Corners of the script runtime's DOM: namespace lookups from every kind of node, cookies that are set and expire, attribute nodes, and an observer whose callback throws.</summary>
public class ScriptRuntimeCornersTests
{
    private static async Task<(List<string> Texts, List<string> Errors)> RunAsync(string script, string body = "")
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
        return (logger.Texts, logger.Errors);
    }

    [Fact]
    public async Task NamespaceLookups_WalkUpFromEveryKindOfNode()
    {
        var (texts, errors) = await RunAsync("""
            var xml = new DOMParser().parseFromString('<r xmlns="urn:d" xmlns:p="urn:p"><c p:a="1"><e/></c><!--note--></r>', 'application/xml');
            var r = xml.documentElement;
            var e = r.firstChild.firstChild;
            var attr = r.firstChild.getAttributeNode('p:a');
            var comment = r.lastChild;
            var out = [];
            out.push(e.lookupNamespaceURI(null), e.lookupNamespaceURI('p'), e.lookupNamespaceURI('zz'));
            out.push(e.lookupPrefix('urn:p'), e.lookupPrefix('urn:d'), e.lookupPrefix('urn:zz'));
            out.push(attr.lookupNamespaceURI('p'), attr.lookupPrefix('urn:p'));
            out.push(xml.lookupNamespaceURI('p'), xml.lookupPrefix('urn:p'));
            out.push(comment.lookupNamespaceURI('p'), comment.lookupPrefix('urn:p'));
            out.push(xml.doctype === null, document.createDocumentFragment().lookupNamespaceURI('p'), document.createDocumentFragment().lookupPrefix('urn:p'));
            out.push(document.implementation.createDocumentType('html', '', '').lookupNamespaceURI('p'));
            out.push(r.isDefaultNamespace('urn:d'), e.isDefaultNamespace('urn:p'));
            console.log(out.join('|'));
            """);

        Assert.Empty(errors);
        Assert.Equal("urn:d|urn:p||p|||urn:p|p|urn:p|p|urn:p|p|true||||true|false", Assert.Single(texts));
    }

    [Fact]
    public async Task Cookies_AreKeptByNameAndRemovedWhenTheyExpire()
    {
        var (texts, errors) = await RunAsync("""
            document.cookie = 'a=1';
            document.cookie = 'b=2; path=/';
            document.cookie = 'plain';
            document.cookie = '=';
            document.cookie = 'gone=1';
            document.cookie = 'gone=; max-age=0';
            document.cookie = 'old=1';
            document.cookie = 'old=1; expires=Thu, 01 Jan 1970 00:00:00 GMT';
            document.cookie = 'late=1; expires=Fri, 31 Dec 9999 23:59:59 GMT';
            document.cookie = 'keep=1; max-age=100; unknown';
            console.log(document.cookie);
            """);

        Assert.Empty(errors);
        Assert.Equal("a=1; b=2; plain; late=1; keep=1", Assert.Single(texts));
    }

    [Fact]
    public async Task AnAttributeNode_IsSetAndRemovedAsANodeOrRefusedAsSomethingElse()
    {
        var (texts, errors) = await RunAsync("""
            var d = document.getElementById('d');
            var a = document.createAttributeNS('urn:x', 'x:title');
            a.value = 'v';
            d.setAttributeNodeNS(a);
            console.log(d.getAttributeNS('urn:x', 'title') + ' ' + d.hasAttribute('x:title'));
            d.setAttributeNS('urn:x', 'x:other', 'w');
            d.setAttributeNS(null, 'plain', 'p');
            console.log(d.attributes.length);
            console.log(d.removeAttributeNode(a) === a);
            try { d.setAttributeNode({}); } catch (e) { console.log(e.name); }
            try { d.removeAttributeNode({}); } catch (e) { console.log(e.name); }
            """, "<div id=d></div>");

        Assert.Empty(errors);
        Assert.Equal(["v true", "4", "true", "TypeError", "TypeError"], texts);
    }

    [Fact]
    public async Task AnObserverWhoseCallbackThrows_IsReportedAndTheScriptGoesOn()
    {
        var (texts, errors) = await RunAsync("""
            var d = document.getElementById('d');
            new MutationObserver(function () { throw new Error('boom'); }).observe(d, { attributes: true });
            new MutationObserver(function () { console.log('second observer ran'); }).observe(d, { attributes: true });
            d.setAttribute('a', '1');
            """, "<div id=d></div>");

        Assert.Single(errors);
        Assert.Contains("boom", errors[0]);
        Assert.Contains("second observer ran", texts);
    }

    [Fact]
    public async Task ARangeCommonAncestor_AndBoundaryLengths_ComeFromTheNodesTheyAreMeasuredOn()
    {
        var (texts, errors) = await RunAsync("""
            var d = document.getElementById('d');
            var doctype = document.implementation.createDocumentType('html', '', '');
            var r = document.createRange();
            r.setStart(d.firstChild, 1);
            r.setEnd(d.lastChild, 1);
            console.log([r.commonAncestorContainer === d, r.toString()].join());
            try { r.setStart(doctype, 1); } catch (e) { console.log(e.name); }
            var comment = document.createComment('abc');
            r.setStart(comment, 2);
            console.log(r.startOffset);
            try { r.setStart(d, 99); } catch (e) { console.log(e.name); }
            var other = document.createRange();
            other.selectNodeContents(d.lastChild);
            try { r.compareBoundaryPoints(Range.START_TO_START, other); } catch (e) { console.log(e.name); }
            """, "<div id=d>first<b>mid</b>last</div>");

        Assert.True(errors.Count == 0, string.Join(" / ", errors));
        Assert.Equal("true,irstmidl", texts[0]);
        Assert.Equal("InvalidNodeTypeError", texts[1]);
        Assert.Equal("2", texts[2]);
        Assert.Equal("IndexSizeError", texts[3]);
        Assert.Equal("WrongDocumentError", texts[4]);
    }
}
