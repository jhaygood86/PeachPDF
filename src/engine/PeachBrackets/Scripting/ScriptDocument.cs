using PeachBrackets.Dom;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using PeachPDF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PeachBrackets.ScriptHosting;

/// <summary>A rectangle of the laid-out page, in CSS pixels.</summary>
/// <param name="X">the distance from the left</param>
/// <param name="Y">the distance from the top</param>
/// <param name="Width">the width</param>
/// <param name="Height">the height</param>
public readonly record struct ScriptBox(double X, double Y, double Width, double Height);

/// <summary>
/// A document whose scripts are about to run: the tree the HTML parser made, which a script changes. Handed to <see cref="IScriptHost.RunAsync"/>.
/// What it holds when the host returns is what the document is styled and laid out from.
/// </summary>
public sealed class ScriptDocument
{
    private readonly HtmlContainerInt _container;

    internal ScriptDocument(HtmlContainerInt container, Document dom, DocumentMode? mode = null, string? contentType = null)
    {
        _container = container;
        Dom = dom;
        Services = new ScriptHostServices(container, dom);
        if (mode is { } given)
            dom.Mode = given;

        IsHtml = dom.IsHtml;
        ContentType = contentType ?? dom.ContentType;
        Root = Wrap(dom);
        dom.Mutated += OnDomMutated;
        dom.LinkActivated += link => LinkActivated?.Invoke(Wrap(link));
    }

    /// <summary>What the host needs of the document besides its tree: the layout reads, fonts, images, canvases, media, colors, the network (see <see cref="ScriptHostServices"/>).</summary>
    public ScriptHostServices Services { get; }

    /// <summary>The DOM the scripts change: the document as it is now.</summary>
    internal Document Dom { get; }

    /// <summary>Whether the document is an HTML document: element names are matched without regard to case and made in lower case.</summary>
    public bool IsHtml { get; }

    internal DocumentMode Mode => Dom.Mode;

    /// <summary>The document's MIME type: <c>text/html</c> for an HTML document, <c>application/xml</c> for one made empty.</summary>
    public string ContentType { get; }

    /// <summary>Makes another, empty document that shares this one's resource loader: what <c>document.implementation</c> and <c>DOMParser</c> hand a script.</summary>
    /// <param name="html">whether it is an HTML document (otherwise an XML one)</param>
    /// <param name="withDocumentType">whether it starts with an HTML document type</param>
    /// <param name="contentType">its MIME type, or null for the default of its kind</param>
    /// <returns>the document</returns>
    public ScriptDocument CreateDocument(bool html, bool withDocumentType, string? contentType = null)
    {
        var dom = new Document(html) { Mode = withDocumentType ? DocumentMode.NoQuirks : DocumentMode.Quirks };
        if (withDocumentType)
            dom.AppendChild(dom.CreateDocumentType("html"));

        return new ScriptDocument(_container, dom, null, contentType) { Probe = Probe };
    }

    /// <summary>Parses HTML into another document, as a browser parses a page.</summary>
    /// <param name="html">the markup</param>
    /// <returns>the document</returns>
    public ScriptDocument ParseDocument(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return new ScriptDocument(_container, HtmlDomParser.ParseDocument(html, scripting: false)) { Probe = Probe };
    }

    // A node that came from another document, and its descendants, now belong to this one.
    internal void Adopt(ScriptNode node)
    {
        var from = node.OwnerDocument;
        if (ReferenceEquals(from, this))
            return;

        // The DOM moves the nodes (and says so to the document they leave); what is left is the handles that say which script document each belongs to.
        Dom.AdoptNode(node.DomNode);

        void Move(Node dom)
        {
            if (dom.Handle is ScriptNode handle)
                handle.OwnerDocument = this;

            foreach (var child in dom.ChildNodes)
                Move(child);

            if (dom is Element element)
            {
                if (element.AttachedShadowRoot is { } shadow)
                    Move(shadow);

                if (element.Content is { } content)
                    Move(content);
            }
        }

        Move(node.DomNode);
        Wrap(node.DomNode);
    }

    /// <summary>Takes a node and its descendants out of the document they are in (detaching them) and makes them this document's.</summary>
    /// <param name="node">the node</param>
    /// <returns>the node</returns>
    public ScriptNode AdoptNode(ScriptNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind == ScriptNodeKind.ShadowRoot)
            throw new InvalidOperationException("A shadow root cannot be adopted.");

        Adopt(node);
        return node;
    }

    /// <summary>The document node: the parent of the <c>html</c> element.</summary>
    public ScriptNode Root { get; }

    /// <summary>Raised for each change a script makes to the tree: the node and what changed. Nothing is built unless something listens.</summary>
    public event Action<ScriptMutation>? Mutated;

    internal int SuppressMutations { get; set; }

    // The DOM says what changed in its own terms; the host is told in the handle's.
    private void OnDomMutated(MutationRecord record)
    {
        if (Mutated is not { } handler || SuppressMutations != 0)
            return;

        ScriptNode[] Wrapped(IReadOnlyList<Node> nodes) => [.. nodes.Select(Wrap)];
        handler(record.Kind switch
        {
            MutationKind.ChildList => new ScriptMutation(ScriptMutationKind.ChildList, Wrap(record.Target), Wrapped(record.AddedNodes), Wrapped(record.RemovedNodes),
                record.PreviousSibling is { } previous ? Wrap(previous) : null, record.NextSibling is { } next ? Wrap(next) : null),
            MutationKind.Attributes => new ScriptMutation(ScriptMutationKind.Attributes, Wrap(record.Target), AttributeName: record.AttributeName, OldValue: record.OldValue),
            _ => new ScriptMutation(ScriptMutationKind.CharacterData, Wrap(record.Target), OldValue: record.OldValue),
        });
    }

    /// <summary>Makes a range that is collapsed at the start of the document (the standard's <c>createRange</c>).</summary>
    public PeachBrackets.Dom.Range CreateRange() => Dom.CreateRange();

    /// <summary>The microtasks of the document (see <see cref="Document.Microtasks"/>).</summary>
    public MicrotaskQueue Microtasks => Dom.Microtasks;

    /// <summary>The selection of the document (the standard's <c>getSelection</c>).</summary>
    public PeachBrackets.Dom.Selection GetSelection() => Dom.GetSelection();

    /// <summary>Makes a walker over the nodes below a root (the standard's <c>createTreeWalker</c>).</summary>
    /// <param name="root">where the walk is</param>
    /// <param name="whatToShow">which kinds of node are shown</param>
    /// <param name="filter">decides whether a node is shown, or null</param>
    public PeachBrackets.Dom.TreeWalker CreateTreeWalker(ScriptNode root, PeachBrackets.Dom.NodeFilterShow whatToShow, PeachBrackets.Dom.NodeFilter? filter) =>
        Dom.CreateTreeWalker(root.AsDomNode, whatToShow, filter);

    /// <summary>Makes an iterator over the nodes below a root (the standard's <c>createNodeIterator</c>).</summary>
    /// <param name="root">where the iteration is</param>
    /// <param name="whatToShow">which kinds of node are shown</param>
    /// <param name="filter">decides whether a node is shown, or null</param>
    public PeachBrackets.Dom.NodeIterator CreateNodeIterator(ScriptNode root, PeachBrackets.Dom.NodeFilterShow whatToShow, PeachBrackets.Dom.NodeFilter? filter) =>
        Dom.CreateNodeIterator(root.AsDomNode, whatToShow, filter);

    /// <summary>The window of the document, the last stop of an event that goes up from it: the one a script sees as its global object.</summary>
    public Window Window => Dom.DefaultView ?? Dom.AttachWindow();

    /// <summary>Where the handlers of the document's nodes and window come from that are not listeners (<c>on&lt;type&gt;</c>); see <see cref="Document.EventHandlerResolver"/>.</summary>
    public Func<EventTarget, string, EventListener?>? EventHandlerResolver
    {
        get => Dom.EventHandlerResolver;
        set => Dom.EventHandlerResolver = value;
    }

    /// <summary>Told when a click that nothing canceled activated a link of the document.</summary>
    public event Action<ScriptNode>? LinkActivated;

    /// <summary>The node an event target is, when it is one of this document's (or already known to a script), or null.</summary>
    /// <param name="target">the event target</param>
    public ScriptNode? ScriptNodeOf(EventTarget? target) =>
        target is Node node ? node.Handle as ScriptNode ?? (ReferenceEquals(node, Dom) || ReferenceEquals(node.OwnerDocument, Dom) ? Wrap(node) : null) : null;

    /// <summary>Makes an event of the legacy <c>createEvent</c> that has no type yet; an interface the DOM does not have gives a plain event.</summary>
    /// <param name="interfaceName"><c>Event</c>, <c>CustomEvent</c>, <c>UIEvent</c>, <c>MouseEvent</c>, <c>KeyboardEvent</c> or <c>FocusEvent</c></param>
    public Event CreateEvent(string interfaceName) => Dom.CreateEvent(interfaceName);

    internal ScriptNode Wrap(Node node)
    {
        if (node.Handle is not ScriptNode handle)
            node.Handle = handle = new ScriptNode(this, node);

        return handle;
    }

    /// <summary>The <c>html</c> element, or null for a document that has none.</summary>
    public ScriptNode? DocumentElement => Root.ChildElements.FirstOrDefault();

    /// <summary>The <c>head</c> element, or null.</summary>
    public ScriptNode? Head => DocumentElement is { } html && IsNamed(html, "html") ? html.ChildElements.FirstOrDefault(e => IsNamed(e, "head")) : null;

    /// <summary>The <c>body</c> element, or null.</summary>
    public ScriptNode? Body => DocumentElement is { } html && IsNamed(html, "html") ? html.ChildElements.FirstOrDefault(e => IsNamed(e, "body") || IsNamed(e, "frameset")) : null;

    private static bool IsNamed(ScriptNode node, string name) => string.Equals(node.TagName, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the document is in quirks mode, limited-quirks mode or neither.</summary>
    public string CompatMode => Mode == DocumentMode.Quirks ? "BackCompat" : "CSS1Compat";

    /// <summary>The address the document's relative references resolve against, or null when it has none.</summary>
    public Uri? BaseUri => _container.DocumentBaseUri;

    /// <summary>The text of the document's <c>title</c> element, with white space collapsed.</summary>
    public string Title
    {
        get
        {
            var title = Descendants(Root).FirstOrDefault(e => IsNamed(e, "title"));
            return title is null ? string.Empty : string.Join(' ', title.TextContent.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries));
        }
    }

    /// <summary>The element with the given <c>id</c>, or null. When several have it, the first in document order.</summary>
    /// <param name="id">the id</param>
    /// <returns>the element, or null</returns>
    public ScriptNode? GetElementById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id.Length == 0 ? null : Descendants(Root).FirstOrDefault(e => e.GetAttribute("id") == id);
    }

    /// <summary>The elements with the given name, in document order. <c>*</c> names every element.</summary>
    /// <param name="tagName">the element name, matched without regard to case</param>
    /// <returns>the elements</returns>
    public IReadOnlyList<ScriptNode> GetElementsByTagName(string tagName)
    {
        ArgumentNullException.ThrowIfNull(tagName);
        return [.. Descendants(Root).Where(e => tagName == "*" || IsNamed(e, tagName))];
    }

    /// <summary>The elements that have all of the given classes (separated by white space), in document order.</summary>
    /// <param name="classNames">the classes</param>
    /// <returns>the elements</returns>
    public IReadOnlyList<ScriptNode> GetElementsByClassName(string classNames)
    {
        ArgumentNullException.ThrowIfNull(classNames);
        var wanted = classNames.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries);
        return wanted.Length == 0 ? [] : [.. Descendants(Root).Where(e => wanted.All(w => e.ClassNames.Contains(w)))];
    }

    /// <summary>The first element in the document that the CSS selector matches, or null.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the element, or null</returns>
    public ScriptNode? QuerySelector(string selector) => Root.QuerySelector(selector);

    /// <summary>The elements in the document that the CSS selector matches, in document order.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the elements</returns>
    public IReadOnlyList<ScriptNode> QuerySelectorAll(string selector) => Root.QuerySelectorAll(selector);

    /// <summary>The <c>script</c> elements in the tree, in document order.</summary>
    public IReadOnlyList<ScriptNode> Scripts => GetElementsByTagName("script");

    /// <summary>Makes an element that is not in the tree.</summary>
    /// <param name="tagName">the element name</param>
    /// <returns>the element</returns>
    public ScriptNode CreateElement(string tagName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tagName);

        var name = IsHtml ? tagName.ToLowerInvariant() : tagName;
        return Wrap(Dom.CreateParsedElement(IsHtml || ContentType == "application/xhtml+xml" ? Namespaces.Html : null, name));
    }

    /// <summary>Makes an attribute that is on no element (the standard's <c>createAttribute</c>).</summary>
    /// <param name="name">the name</param>
    /// <returns>the attribute</returns>
    public PeachBrackets.Dom.Attr CreateAttribute(string name) => Dom.CreateAttribute(name);

    /// <summary>Makes an attribute in a namespace that is on no element (the standard's <c>createAttributeNS</c>).</summary>
    /// <param name="namespaceUri">the namespace, or null</param>
    /// <param name="qualifiedName">the name, with its prefix if it has one</param>
    /// <returns>the attribute</returns>
    public PeachBrackets.Dom.Attr CreateAttributeNs(string? namespaceUri, string qualifiedName) => Dom.CreateAttributeNS(namespaceUri, qualifiedName);

    /// <summary>Makes an element in a namespace that is not in the tree (the standard's <c>createElementNS</c>).</summary>
    /// <param name="namespaceUri">the namespace, or null</param>
    /// <param name="qualifiedName">the name, with its prefix if it has one</param>
    /// <returns>the element</returns>
    public ScriptNode CreateElementNs(string? namespaceUri, string qualifiedName) => Wrap(Dom.CreateElementNS(namespaceUri, qualifiedName));

    /// <summary>Makes a document of this one's kind from a DOM document the DOM parsed (what <c>DOMParser</c> hands a script).</summary>
    /// <param name="parsed">the parsed document</param>
    /// <returns>the document</returns>
    public ScriptDocument FromParsed(Document parsed) => new(_container, parsed) { Probe = Probe };

    /// <summary>The document type node among the document's children, or null.</summary>
    public ScriptNode? DocumentType => Root.Children.FirstOrDefault(c => c.Kind == ScriptNodeKind.DocumentType);

    /// <summary>Makes a comment that is not in the tree.</summary>
    /// <param name="data">the comment's text</param>
    /// <returns>the node</returns>
    public ScriptNode CreateComment(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Wrap(Dom.CreateComment(data));
    }

    /// <summary>Makes a processing instruction that is not in the tree.</summary>
    /// <param name="target">the target</param>
    /// <param name="data">the data</param>
    /// <returns>the node</returns>
    public ScriptNode CreateProcessingInstruction(string target, string data)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(data);
        return Wrap(Dom.CreateProcessingInstruction(target, data));
    }

    /// <summary>Makes a document type that is not in the tree.</summary>
    /// <param name="name">the name</param>
    /// <param name="publicId">the public identifier</param>
    /// <param name="systemId">the system identifier</param>
    /// <returns>the node</returns>
    public ScriptNode CreateDocumentType(string name, string publicId, string systemId)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Wrap(Dom.CreateDocumentType(name, publicId ?? string.Empty, systemId ?? string.Empty));
    }

    /// <summary>Makes a CDATA section (a text node of an XML document) that is not in the tree.</summary>
    /// <param name="data">the text</param>
    /// <returns>the node</returns>
    public ScriptNode CreateCDataSection(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Wrap(new CDataSection(Dom, data));
    }

    /// <summary>Makes a text node that is not in the tree.</summary>
    /// <param name="text">the text</param>
    /// <returns>the node</returns>
    public ScriptNode CreateTextNode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Wrap(Dom.CreateTextNode(text));
    }

    /// <summary>
    /// Makes a node for each child of the HTML <paramref name="html"/> and puts them in a holder that is not in the tree (what a document
    /// fragment is for). The holder's children are the nodes.
    /// </summary>
    /// <param name="html">the markup</param>
    /// <returns>the holder</returns>
    public ScriptNode CreateFragment(string html) => CreateFragment(html, declarativeShadowRoots: false);

    /// <summary>As <see cref="CreateFragment(string)"/>, with a choice of whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent.</summary>
    /// <param name="html">the markup</param>
    /// <param name="declarativeShadowRoots">whether such a template is a shadow root (the HTML*Unsafe methods) or stays a template (<c>innerHTML</c>)</param>
    /// <returns>the holder</returns>
    public ScriptNode CreateFragment(string html, bool declarativeShadowRoots)
    {
        ArgumentNullException.ThrowIfNull(html);

        return Wrap(HtmlDomParser.ParseFragment(html, Dom, [], declarativeShadowRoots));
    }

    /// <summary>As <see cref="CreateFragment(string)"/>, parsing the markup as it is parsed for an element of the tree that it is going to be put in or next to.</summary>
    /// <param name="html">the markup</param>
    /// <param name="context">the element the markup goes into: in MathML, an element that closes itself (<c>&lt;mspace/&gt;</c>) is closed</param>
    /// <returns>the holder</returns>
    public ScriptNode CreateFragment(string html, ScriptNode context) => CreateFragment(html, context, declarativeShadowRoots: false);

    /// <summary>As <see cref="CreateFragment(string, ScriptNode)"/>, with a choice of whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent.</summary>
    /// <param name="html">the markup</param>
    /// <param name="context">the element the markup goes into</param>
    /// <param name="declarativeShadowRoots">whether such a template is a shadow root (the HTML*Unsafe methods) or stays a template (<c>innerHTML</c>)</param>
    /// <returns>the holder</returns>
    public ScriptNode CreateFragment(string html, ScriptNode context, bool declarativeShadowRoots)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(context);
        // The markup was parsed inside the element it goes into; what it made is taken out of that into a holder of its own.
        var holder = Dom.CreateDocumentFragment();
        foreach (var child in context.ParseFragmentInContext(html, declarativeShadowRoots).ChildNodes.ToArray())
            holder.AppendChild(child);

        return Wrap(holder);
    }

    /// <summary>Makes an empty fragment: a holder that is not in the tree, whose children replace it when it is inserted.</summary>
    /// <returns>the fragment</returns>
    public ScriptNode CreateEmptyFragment() => Wrap(Dom.CreateDocumentFragment());

    // ---- What moved to ScriptHostServices: the same members, over the handle's types, until the handle is gone.
    private static Element El(ScriptNode node) => node.DomNode as Element ?? throw new InvalidOperationException("The node is not an element.");

    private ScriptNode? Handle(Element? element) => element is null ? null : Wrap(element);

    private IEnumerable<ScriptNode> Descendants(ScriptNode node)
    {
        foreach (var child in node.DomNode.ChildNodes.ToArray())
        {
            if (child is not Element)
                continue;

            var wrapped = Wrap(child);
            yield return wrapped;

            foreach (var inner in Descendants(wrapped))
                yield return inner;
        }
    }

    /// <summary>Tells the document where a script asked the page to be scrolled to (see <see cref="ScriptHostServices.RequestScroll"/>).</summary>
    public void RequestScroll(double x, double y) => Services.RequestScroll(x, y);

    internal Func<Document, int, Func<Element, (double Width, double Height)?>?, ValueTask<HtmlDocument>>? Probe { get => Services.Probe; set => Services.Probe = value; }

    internal Func<Document, int, Func<Element, (double Width, double Height)?>?, ValueTask<HtmlDocument>>? HostProbe { get => Services.HostProbe; set => Services.HostProbe = value; }

    internal Func<Element, TimeSpan?>? MediaPositionOf { get => Services.MediaPositionOf; set => Services.MediaPositionOf = value; }

    internal bool EndHostProbe() => Services.EndHostProbe();

    internal bool SyncHostTree() => Services.SyncHostTree();

    internal void BeginLivePhase() => Services.BeginLivePhase();

    internal void EndLivePhase() => Services.EndLivePhase();

    internal void BeginFrozenPhase() => Services.BeginFrozenPhase();

    internal void ReleaseProbe() => Services.ReleaseProbe();

    internal void PublishCanvasPaintings(Dictionary<int, ScriptCanvasPainting> target) => Services.PublishCanvasPaintings(target);

    internal List<ScriptNode> ElementsInOrder() => [.. Services.ElementsInOrder().Select(Wrap)];

    internal string Serialize() => Services.Serialize();

    internal Func<Element, (double Width, double Height)?>? PlaceholderSizeOf => Services.PlaceholderSizeOf;

    internal void NoteChanged() => Services.NoteChanged();

    /// <summary>The element a script gave the focus (see <see cref="ScriptHostServices.FocusedElement"/>).</summary>
    public ScriptNode? FocusedElement { get => Handle(Services.FocusedElement); set => Services.FocusedElement = value is null ? null : El(value); }

    /// <summary>Where a media element's live player is (see <see cref="ScriptHostServices.LiveMediaPosition"/>).</summary>
    public Func<ScriptNode, TimeSpan?>? LiveMediaPosition
    {
        get;
        set
        {
            field = value;
            Services.LiveMediaPosition = value is null ? null : element => value(Wrap(element));
        }
    }

    /// <summary>The size of the viewport the page is shown in (see <see cref="ScriptHostServices.ViewportSize"/>).</summary>
    public (double Width, double Height) ViewportSize => Services.ViewportSize;

    /// <summary>See <see cref="ScriptHostServices.ProbeRefusals"/>.</summary>
    public string ProbeRefusals => Services.ProbeRefusals;

    /// <summary>See <see cref="ScriptHostServices.ProbeUpdates"/>.</summary>
    public int ProbeUpdates => Services.ProbeUpdates;

    /// <summary>See <see cref="ScriptHostServices.ProbeUpdateTime"/>.</summary>
    public TimeSpan ProbeUpdateTime => Services.ProbeUpdateTime;

    /// <summary>See <see cref="ScriptHostServices.EngineWorkBytes"/>.</summary>
    public long EngineWorkBytes => Services.EngineWorkBytes;

    /// <summary>See <see cref="ScriptHostServices.ProbeBuilds"/>.</summary>
    public int ProbeBuilds => Services.ProbeBuilds;

    /// <summary>See <see cref="ScriptHostServices.ProbeTime"/>.</summary>
    public TimeSpan ProbeTime => Services.ProbeTime;

    /// <summary>See <see cref="ScriptHostServices.CanMeasure"/>.</summary>
    public bool CanMeasure => Services.CanMeasure;

    /// <summary>See <see cref="ScriptHostServices.GetLayoutBox"/>.</summary>
    public ScriptBox? GetLayoutBox(ScriptNode element) => Services.GetLayoutBox(El(element));

    /// <summary>See <see cref="ScriptHostServices.GetBoundingBoxes"/>.</summary>
    public (ScriptBox Box, ScriptBox Transformed)? GetBoundingBoxes(ScriptNode element) => Services.GetBoundingBoxes(El(element));

    /// <summary>See <see cref="ScriptHostServices.RenderElement"/>.</summary>
    public ScriptElementPicture? RenderElement(ScriptNode element) => Services.RenderElement(El(element));

    /// <summary>See <see cref="ScriptHostServices.GetTextRects"/>.</summary>
    public IReadOnlyList<ScriptBox> GetTextRects(ScriptNode element, int from, int to) => Services.GetTextRects(El(element), from, to);

    /// <summary>See <see cref="ScriptHostServices.GetCaretAt"/>.</summary>
    public (ScriptNode Element, int Offset)? GetCaretAt(double x, double y) => Services.GetCaretAt(x, y) is { } caret ? (Wrap(caret.Element), caret.Offset) : null;

    /// <summary>See <see cref="ScriptHostServices.GetComputedValue"/>.</summary>
    public string? GetComputedValue(ScriptNode element, string property) => Services.GetComputedValue(El(element), property);

    /// <summary>See <see cref="ScriptHostServices.SupportsDeclaration"/>.</summary>
    public bool SupportsDeclaration(string property, string value) => Services.SupportsDeclaration(property, value);

    /// <summary>See <see cref="ScriptHostServices.KnowsProperty"/>.</summary>
    public bool KnowsProperty(string property) => Services.KnowsProperty(property);

    /// <summary>See <see cref="ScriptHostServices.AllowsStyleAttribute"/>.</summary>
    public bool AllowsStyleAttribute(string value) => Services.AllowsStyleAttribute(value);

    /// <summary>The global objects the host of the document asked for (see <see cref="ScriptHostServices.Apis"/>).</summary>
    public IReadOnlyList<ScriptApi> Apis { get => Services.Apis; internal set => Services.Apis = value; }

    /// <summary>See <see cref="ScriptHostServices.KeepAlive"/>.</summary>
    public bool KeepAlive { get => Services.KeepAlive; set => Services.KeepAlive = value; }

    /// <summary>See <see cref="ScriptHostServices.HostState"/>.</summary>
    public object? HostState { get => Services.HostState; set => Services.HostState = value; }

    /// <summary>See <see cref="ScriptHostServices.NavigationRequested"/>.</summary>
    public event Action<ScriptNavigation>? NavigationRequested { add => Services.NavigationRequested += value; remove => Services.NavigationRequested -= value; }

    /// <summary>See <see cref="ScriptHostServices.RequestNavigation"/>.</summary>
    public void RequestNavigation(ScriptNavigation navigation) => Services.RequestNavigation(navigation);

    /// <summary>How many changes have been made to the tree so far (see <see cref="ScriptHostServices.Version"/>).</summary>
    public int Version => Services.Version;

    /// <summary>See <see cref="ScriptHostServices.GetSvgFilter"/>.</summary>
    public ScriptSvgFilter? GetSvgFilter(string id) => Services.GetSvgFilter(id);

    /// <summary>See <see cref="ScriptHostServices.FontFacesLoaded"/>.</summary>
    public bool FontFacesLoaded => Services.FontFacesLoaded;

    /// <summary>See <see cref="ScriptHostServices.LoadFontFacesAsync"/>.</summary>
    public ValueTask LoadFontFacesAsync() => Services.LoadFontFacesAsync();

    /// <summary>See <see cref="ScriptHostServices.IsFontSource"/>.</summary>
    public bool IsFontSource(string source) => Services.IsFontSource(source);

    /// <summary>See <see cref="ScriptHostServices.LoadFontFaceAsync"/>.</summary>
    public ValueTask<bool> LoadFontFaceAsync(string family, string? source, byte[]? data, string? weight, string? style, string? stretch, string? unicodeRange) =>
        Services.LoadFontFaceAsync(family, source, data, weight, style, stretch, unicodeRange);

    /// <summary>See <see cref="ScriptHostServices.BaseAddress"/>.</summary>
    public Uri? BaseAddress => Services.BaseAddress;

    /// <summary>See <see cref="ScriptHostServices.SendAsync"/>.</summary>
    public ValueTask<ScriptNetworkResponse?> SendAsync(ScriptNetworkRequest request, CancellationToken cancellationToken = default) => Services.SendAsync(request, cancellationToken);

    /// <summary>See <see cref="ScriptHostServices.SetCanvasPainting"/>.</summary>
    public void SetCanvasPainting(ScriptNode canvas, ScriptCanvasPainting? painting) => Services.SetCanvasPainting(El(canvas), painting);

    /// <summary>See <see cref="ScriptHostServices.TryParseColor(string, out PeachDrawing.Core.PaintColor)"/>.</summary>
    public bool TryParseColor(string css, out PeachDrawing.Core.PaintColor color) => Services.TryParseColor(css, out color);

    /// <summary>See <see cref="ScriptHostServices.TryParseColor(string, Element?, out PeachDrawing.Core.PaintColor)"/>.</summary>
    public bool TryParseColor(string css, ScriptNode? element, out PeachDrawing.Core.PaintColor color) => Services.TryParseColor(css, element is null ? null : El(element), out color);

    /// <summary>See <see cref="ScriptHostServices.TryParseColor(string, Element?, out PeachDrawing.Core.PaintColor, out string?)"/>.</summary>
    public bool TryParseColor(string css, ScriptNode? element, out PeachDrawing.Core.PaintColor color, out string? serialized) =>
        Services.TryParseColor(css, element is null ? null : El(element), out color, out serialized);

    /// <summary>See <see cref="ScriptHostServices.InterpolateGradientStops"/>.</summary>
    public List<(double Offset, PeachDrawing.Core.PaintColor Color)> InterpolateGradientStops(IReadOnlyList<(double Offset, PeachDrawing.Core.PaintColor Color)> stops) => Services.InterpolateGradientStops(stops);

    /// <summary>See <see cref="ScriptHostServices.TryParseNonNegativeInteger"/>.</summary>
    public static bool TryParseNonNegativeInteger(string? text, out uint value) => ScriptHostServices.TryParseNonNegativeInteger(text, out value);

    /// <summary>See <see cref="ScriptHostServices.GetFont"/>.</summary>
    public PeachDrawing.Core.Font? GetFont(string family, double sizePixels, PeachDrawing.Core.PaintFontStyle style, double weight) => Services.GetFont(family, sizePixels, style, weight);

    /// <summary>See <see cref="ScriptHostServices.GetFallbackFont"/>.</summary>
    public PeachDrawing.Core.Font? GetFallbackFont(System.Text.Rune rune, double sizePixels, PeachDrawing.Core.PaintFontStyle style, double weight) => Services.GetFallbackFont(rune, sizePixels, style, weight);

    /// <summary>See <see cref="ScriptHostServices.CreateMeasuringCanvas"/>.</summary>
    public PeachDrawing.Core.Canvas? CreateMeasuringCanvas() => Services.CreateMeasuringCanvas();

    /// <summary>See <see cref="ScriptHostServices.CreateCanvasSurface(int, int)"/>.</summary>
    public PeachDrawing.Core.OffscreenSurface? CreateCanvasSurface(int widthPixels, int heightPixels) => Services.CreateCanvasSurface(widthPixels, heightPixels);

    /// <summary>See <see cref="ScriptHostServices.CreateCanvasSurface(int, int, bool)"/>.</summary>
    public PeachDrawing.Core.OffscreenSurface? CreateCanvasSurface(int widthPixels, int heightPixels, bool wide) => Services.CreateCanvasSurface(widthPixels, heightPixels, wide);

    /// <summary>See <see cref="ScriptHostServices.CreateWideImage"/>.</summary>
    public PeachDrawing.Core.Image? CreateWideImage(int widthPixels, int heightPixels, System.ReadOnlySpan<float> straightRgba) => Services.CreateWideImage(widthPixels, heightPixels, straightRgba);

    /// <summary>See <see cref="ScriptHostServices.DecodeImage"/>.</summary>
    public PeachDrawing.Core.Image? DecodeImage(byte[] bytes) => Services.DecodeImage(bytes);

    /// <summary>See <see cref="ScriptHostServices.ConvertImageToColorSpace"/>.</summary>
    public (int Width, int Height, byte[]? Bytes, float[]? Floats)? ConvertImageToColorSpace(PeachDrawing.Core.Image image, string colorSpace, bool wide) => Services.ConvertImageToColorSpace(image, colorSpace, wide);

    /// <summary>See <see cref="ScriptHostServices.EncodeImage"/>.</summary>
    public byte[]? EncodeImage(int width, int height, byte[]? straightBytes, float[]? straightFloats, string colorSpace, string mimeType, double? quality, out string writtenType) =>
        Services.EncodeImage(width, height, straightBytes, straightFloats, colorSpace, mimeType, quality, out writtenType);

    /// <summary>See <see cref="ScriptHostServices.UprightImage"/>.</summary>
    public PeachDrawing.Core.Image UprightImage(PeachDrawing.Core.Image image) => Services.UprightImage(image);

    /// <summary>See <see cref="ScriptHostServices.UnorientedImage"/>.</summary>
    public PeachDrawing.Core.Image UnorientedImage(PeachDrawing.Core.Image image) => Services.UnorientedImage(image);

    /// <summary>See <see cref="ScriptHostServices.ConvertMediaPixelsToDisplayP3"/>.</summary>
    public float[]? ConvertMediaPixelsToDisplayP3(byte[] straightRgba, int widthPixels, int heightPixels, PeachBrackets.Media.MediaColorSpace from) =>
        Services.ConvertMediaPixelsToDisplayP3(straightRgba, widthPixels, heightPixels, from);

    /// <summary>See <see cref="ScriptHostServices.HasMediaProvider"/>.</summary>
    public bool HasMediaProvider => Services.HasMediaProvider;

    /// <summary>See <see cref="ScriptHostServices.CanPlayMediaType"/>.</summary>
    public string CanPlayMediaType(string mimeType) => Services.CanPlayMediaType(mimeType);

    /// <summary>See <see cref="ScriptHostServices.GetMediaFinalAddress"/>.</summary>
    public string? GetMediaFinalAddress(PeachBrackets.Media.IMediaSession session) => Services.GetMediaFinalAddress(session);

    /// <summary>See <see cref="ScriptHostServices.OpenMediaAsync"/>.</summary>
    public ValueTask<PeachBrackets.Media.IMediaSession?> OpenMediaAsync(string address, PeachBrackets.Media.MediaKind kind, string? contentType, string? crossOrigin, bool muted, bool loop, PeachBrackets.Media.MediaPreload preload) =>
        Services.OpenMediaAsync(address, kind, contentType, crossOrigin, muted, loop, preload);

    /// <summary>See <see cref="ScriptHostServices.DeclaresColorSpace"/>.</summary>
    public bool DeclaresColorSpace(PeachDrawing.Core.Image image) => Services.DeclaresColorSpace(image);

    /// <summary>See <see cref="ScriptHostServices.GetLoadedImage"/>.</summary>
    public PeachDrawing.Core.Image? GetLoadedImage(string address) => Services.GetLoadedImage(address);

    /// <summary>See <see cref="ScriptHostServices.IsSvgImage"/>.</summary>
    public bool IsSvgImage(string address) => Services.IsSvgImage(address);

    /// <summary>See <see cref="ScriptHostServices.DrawSvgImage"/>.</summary>
    public bool DrawSvgImage(PeachDrawing.Core.Canvas canvas, string address, PeachDrawing.Core.Rect viewport) => Services.DrawSvgImage(canvas, address, viewport);

    /// <summary>See <see cref="ScriptHostServices.LoadImageAsync"/>.</summary>
    public ValueTask<ScriptImageInfo?> LoadImageAsync(string address) => Services.LoadImageAsync(address);

    /// <summary>See <see cref="ScriptHostServices.TryTransformMathAuto"/>.</summary>
    public static bool TryTransformMathAuto(string text, out string mapped) => ScriptHostServices.TryTransformMathAuto(text, out mapped);

    /// <summary>See <see cref="ScriptHostServices.LoadTextAsync"/>.</summary>
    public ValueTask<string?> LoadTextAsync(string address) => Services.LoadTextAsync(address);

    /// <summary>See <see cref="ScriptHostServices.OrdinalOf"/>.</summary>
    public int OrdinalOf(ScriptNode element) => Services.OrdinalOf(El(element));

    /// <summary>See <see cref="ScriptHostServices.SetPlaceholderSize"/>.</summary>
    public void SetPlaceholderSize(ScriptNode canvas, double width, double height) => Services.SetPlaceholderSize(El(canvas), width, height);
}
