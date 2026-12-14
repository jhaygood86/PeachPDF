using System;
using System.Linq;
using Jint;
using Jint.Native;
using Jint.Runtime;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // Makes the event a user's input is: trusted, bubbling and cancelable (a focus change neither bubbles nor cancels), with the members of its interface.
    private EventObject MakeInputEvent(ScriptInput input)
    {
        var make = Engine.Evaluate("""
            (function (type, key, code, keyCode, button, x, y) {
                if (type === 'keydown' || type === 'keyup' || type === 'keypress')
                    return new KeyboardEvent(type, { bubbles: true, cancelable: true, composed: true, key: key, code: code, keyCode: keyCode, which: keyCode });
                if (type === 'focus' || type === 'blur')
                    return new FocusEvent(type, { bubbles: false, cancelable: false, composed: true });
                return new MouseEvent(type, { bubbles: true, cancelable: true, composed: true, button: button, clientX: x, clientY: y });
            })
            """);
        var ev = (EventObject)make.Call(JsValue.Undefined,
            [Js.Str(input.Type), Js.Str(input.Key ?? string.Empty), Js.Str(input.Code ?? string.Empty), Js.Num(input.KeyCode), Js.Num(input.Button), Js.Num(input.ClientX), Js.Num(input.ClientY)]);
        ev.Trusted = true;
        return ev;
    }

    /// <summary>Delivers a user's input to the document as an event on <paramref name="target"/>, then does what a browser does when no script cancelled it.</summary>
    /// <returns>false when a script cancelled the event</returns>
    public bool DispatchInput(DomNode? target, ScriptInput input)
    {
        _dispatchingInput = true;
        try
        {
            return DispatchInputCore(target, input);
        }
        finally
        {
            _dispatchingInput = false;
        }
    }

    // Set while an input event is being delivered: a scroll a script asks for then is not reported to the host (see DomDocument.RequestScroll).
    private bool _dispatchingInput;

    private bool DispatchInputCore(DomNode? target, ScriptInput input)
    {
        // The reftest harness's "the page has been rendered" signal, sent to the root element and bubbling up to the window: a test that changes the page after its first
        // rendering listens for it on either.
        if (input.Type == "TestRendered")
            return DispatchEvent(Wrap(Document.DocumentElement ?? (DomNode)Document), CreateEvent("TestRendered", bubbles: true, cancelable: false));

        var node = target ?? Document;
        var allowed = DispatchEvent(Wrap(node), MakeInputEvent(input));

        // Enter on a focused link follows it, as a click would (the HTML standard's activation behavior for a link, by the keyboard).
        if (allowed && input.Type == "keydown" && input.Key == "Enter" && IsLink(node))
            Engine.Evaluate("(function (e) { e.click(); })").Call(JsValue.Undefined, [Wrap(node)]);

        return allowed;
    }

    // The page's own document, or the document a frame of the page shows now.
    private bool IsActiveDocument(DomDocument document)
    {
        if (!ReferenceEquals(document, Document))
            return ReferenceEquals(document, TopRuntime.Document) || _windows.ContainsKey(document) || FrameRuntimeOf(document) is not null;

        // This runtime's own document is the one its frame shows only while every frame around it still holds the runtime (a frame that went elsewhere dropped it).
        for (var runtime = this; runtime._framesParent is { } parent; runtime = parent)
        {
            if (!parent._frameRuntimes.Contains(runtime))
                return false;
        }

        return true;
    }

    private static bool IsLink(DomNode node) =>
        node is DomElement && node.LocalName?.ToLowerInvariant() is "a" or "area" && node.HasAttribute("href");

    // The activation behavior of a link a click was not cancelled on: a script address runs; any other is a navigation the host decides about.
    private void ActivateLink(DomNode link)
    {
        // A link of a document that is not fully active (a frame's earlier document, once the frame has gone elsewhere) follows nothing; without this a load handler that clicks
        // such a link sent the frame away again on every load, for ever.
        if (!IsActiveDocument(DocumentOf(link)))
            return;

        var href = link.GetAttribute("href")?.Trim() ?? string.Empty;
        if (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Engine.Evaluate(Uri.UnescapeDataString(href["javascript:".Length..]));
            }
            catch (Exception error) when (IsScriptFailure(error))
            {
                ReportError(error);
            }

            return;
        }

        var document = DocumentOf(link);
        var url = Uri.TryCreate(ServicesOf(document).BaseAddress, href, out var resolved) ? resolved.AbsoluteUri : href;
        var target = link.GetAttribute("target") ?? string.Empty;
        var context = ReferenceEquals(document, Document) ? this : FrameRuntimeOf(document) ?? this;

        // A link names the browsing context it opens in: its own frame, the frame around it, the whole page, or a frame by name. Only what is not a frame goes to the host.
        if (context.TryNavigateFrameTarget(target, url, link))
            return;

        // A host that shows the windows the page opens gets a new browsing context for a name no context has (_blank, or a name not yet used), as window.open makes one; the
        // others still get the navigation and decide themselves. A link to _blank does not give the new window an opener (the standard's implied noopener).
        var browsing = context.Services.BrowsingContext;
        if (browsing.HasAuxiliaryOpenedHandler && browsing.ChooseNavigable(target) is null && Uri.TryCreate(url, UriKind.Absolute, out var opened) && opened.Scheme != "javascript")
        {
            var rel = (link.GetAttribute("rel") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var noOpener = target.Equals("_blank", StringComparison.OrdinalIgnoreCase) || rel.Any(token => token.Equals("noopener", StringComparison.OrdinalIgnoreCase) || token.Equals("noreferrer", StringComparison.OrdinalIgnoreCase));
            browsing.OpenAuxiliary(target.StartsWith('_') ? string.Empty : target, opened, noOpener);
            return;
        }

        ServicesOf(document).RequestNavigation(new ScriptNavigation(url, target, link.GetAttribute("rel") ?? string.Empty, (PeachBrackets.Dom.Element)link));
    }

    /// <summary>
    /// Asks the browsing context tree to navigate: <see cref="PeachBrackets.Navigation.BrowsingContext.Navigate"/> chooses the context the target names and applies the sandbox rules. True when a frame
    /// took the address or the sandbox refused it; false leaves it to the host (the page itself, a new window, an unknown name).
    /// </summary>
    private bool TryNavigateFrameTarget(string target, string url, DomNode source)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme == "javascript")
            return false;

        var context = Services.BrowsingContext;
        if (context.ChooseNavigable(target) is not { } chosen)
            return false;

        // The sandbox refuses: the click is swallowed. The page itself (a top-level context) is the host's to load, as is a window it opened.
        if (!context.MayNavigate(chosen, userActivated: true))
            return true;

        return !chosen.IsTop && context.Navigate(target, address, userActivated: true) == PeachBrackets.Navigation.NavigationOutcome.Navigated;
    }

    // The body of the POST form being submitted, until the frame it navigates takes it.
    private (byte[] Body, string ContentType)? _pendingPost;

    // A submitted form of a frame goes to the address its action and entries make, in the frame its target names. Only a GET form is followed here: a POST has a body the frame loader
    // cannot send, and a form of the page itself is submitted by the host (HtmlDocument.CreateFormSubmission).
    private void SubmitForm(DomElement form, DomElement? submitter)
    {
        var document = DocumentOf(form);
        var context = ReferenceEquals(document, Document) ? this : FrameRuntimeOf(document) ?? this;
        if ((context.Services.BrowsingContext.Sandboxing & PeachBrackets.Security.SandboxingFlags.Forms) != 0)
            return;

        string Pick(string attribute) => (submitter?.GetAttribute("form" + attribute) ?? form.GetAttribute(attribute) ?? string.Empty).Trim();
        var method = Pick("method").ToLowerInvariant();
        if (method is "dialog")
            return;

        var target = Pick("target");
        var action = Pick("action");
        var baseAddress = ServicesOf(document).BaseAddress;
        if (!Uri.TryCreate(baseAddress, action.Length == 0 ? baseAddress?.AbsoluteUri ?? string.Empty : action, out var destination) || destination.Scheme is not ("http" or "https"))
            return;

        var entries = form.ConstructEntryList(submitter);
        if (method == "post")
        {
            // The body of a POST goes with the navigation of the frame that takes it: urlencoded, plain text or multipart/form-data.
            var enctype = Pick("enctype").ToLowerInvariant();
            var plain = enctype == "text/plain";
            if (enctype == "multipart/form-data")
            {
                var boundary = "----PeachBoundary" + Guid.NewGuid().ToString("N");
                var multipart = new System.Text.StringBuilder();
                foreach (var entry in entries)
                {
                    multipart.Append("--").Append(boundary).Append("\r\nContent-Disposition: form-data; name=\"")
                        .Append(entry.Key.Replace("\r\n", "%0D%0A", StringComparison.Ordinal).Replace("\"", "%22", StringComparison.Ordinal)).Append("\"\r\n\r\n")
                        .Append(entry.Value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal)).Append("\r\n");
                }

                multipart.Append("--").Append(boundary).Append("--\r\n");
                context.TopRuntime._pendingPost = (System.Text.Encoding.UTF8.GetBytes(multipart.ToString()), "multipart/form-data; boundary=" + boundary);
            }
            else
            {
                var text = plain
                    ? string.Concat(entries.Select(entry => entry.Key + "=" + entry.Value + "\r\n"))
                    : string.Join('&', entries.Select(entry => FormEncode(entry.Key) + "=" + FormEncode(entry.Value)));
                context.TopRuntime._pendingPost = (System.Text.Encoding.UTF8.GetBytes(text), plain ? "text/plain" : "application/x-www-form-urlencoded");
            }

            try
            {
                if (context.TryNavigateFrameTarget(target, destination.AbsoluteUri, form))
                    return;
            }
            finally
            {
                context.TopRuntime._pendingPost = null;
            }

            // The page's own POST (or a new window) is the host's, with its form.
            if (!(context._framesParent is null && target.Length == 0))
                ServicesOf(document).RequestNavigation(new ScriptNavigation(destination.AbsoluteUri, target, string.Empty, form));
            return;
        }

        var query = string.Join('&', entries.Select(entry => FormEncode(entry.Key) + "=" + FormEncode(entry.Value)));
        var url = new UriBuilder(destination) { Query = query }.Uri.AbsoluteUri;
        if (context.TryNavigateFrameTarget(target, url, form))
            return;

        // The page's own form (or a new window) is the host's.
        if (context._framesParent is null && target.Length == 0)
            return;

        ServicesOf(document).RequestNavigation(new ScriptNavigation(url, target, string.Empty, form));
    }

    // application/x-www-form-urlencoded: UTF-8, line breaks as CRLF, a space as a plus, everything but ASCII letters, digits and *-._ percent-encoded.
    private static string FormEncode(string text)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n")))
        {
            if (b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9') or (byte)'*' or (byte)'-' or (byte)'.' or (byte)'_')
                builder.Append((char)b);
            else if (b == (byte)' ')
                builder.Append('+');
            else
                builder.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    // <meta http-equiv=refresh content="seconds; url=...">: the frame goes to the address after that long (on the virtual clock), or reloads the same document when there is no address.
    private void ScheduleMetaRefresh(DomNode frameElement, DomDocument loaded, Uri? loadedAddress)
    {
        foreach (var meta in loaded.QuerySelectorAll("meta[http-equiv]"))
        {
            if (!string.Equals(meta.GetAttribute("http-equiv")?.Trim(), "refresh", StringComparison.OrdinalIgnoreCase) || meta.GetAttribute("content") is not { } content)
                continue;

            var text = content.Trim();
            var split = text.IndexOfAny([';', ',', ' ', '\t', '\n', '\f', '\r']);
            var delayText = split < 0 ? text : text[..split];
            if (!double.TryParse(delayText.TrimEnd('.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
                continue;

            var rest = split < 0 ? string.Empty : text[(split + 1)..].TrimStart(';', ',', ' ', '\t', '\n', '\f', '\r');
            var address = string.Empty;
            if (rest.StartsWith("url", StringComparison.OrdinalIgnoreCase))
            {
                rest = rest[3..].TrimStart();
                if (rest.StartsWith('='))
                    address = rest[1..].Trim().Trim('\'', '"');
            }
            else if (rest.Length > 0)
            {
                address = rest.Trim('\'', '"');
            }

            var resolved = address.Length == 0 ? loadedAddress : Uri.TryCreate(loadedAddress ?? Services.BaseUri, address, out var made) ? made : null;
            if (resolved is null || resolved.Scheme is not ("http" or "https"))
                return;

            // A refresh to the very address loaded with no delay would loop for ever.
            if (seconds == 0 && resolved == loadedAddress)
                return;

            AddTimer(Js.Function(Engine, "metaRefresh", 0, (_, _) =>
            {
                if (frameElement.IsConnected)
                    _frameNavigator?.Invoke(frameElement, resolved.AbsoluteUri);

                return JsValue.Undefined;
            }), seconds * 1000, [], repeat: false, frame: false);
            return;
        }
    }
}
