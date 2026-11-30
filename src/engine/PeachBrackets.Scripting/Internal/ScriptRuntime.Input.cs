using System;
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
    public bool DispatchInput(ScriptNode? target, ScriptInput input)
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

    // Set while an input event is being delivered: a scroll a script asks for then is not reported to the host (see ScriptDocument.RequestScroll).
    private bool _dispatchingInput;

    private bool DispatchInputCore(ScriptNode? target, ScriptInput input)
    {
        // The reftest harness's "the page has been rendered" signal, sent to the root element and bubbling up to the window: a test that changes the page after its first
        // rendering listens for it on either.
        if (input.Type == "TestRendered")
            return DispatchEvent(Wrap(Document.DocumentElement ?? Document.Root), CreateEvent("TestRendered", bubbles: true, cancelable: false));

        var node = target ?? Document.Root;
        var allowed = DispatchEvent(Wrap(node), MakeInputEvent(input));

        // Enter on a focused link follows it, as a click would (the HTML standard's activation behavior for a link, by the keyboard).
        if (allowed && input.Type == "keydown" && input.Key == "Enter" && IsLink(node))
            Engine.Evaluate("(function (e) { e.click(); })").Call(JsValue.Undefined, [Wrap(node)]);

        return allowed;
    }

    private static bool IsLink(ScriptNode node) =>
        node.Kind == ScriptNodeKind.Element && node.TagName?.ToLowerInvariant() is "a" or "area" && node.HasAttribute("href");

    // The activation behavior of a link a click was not cancelled on: a script address runs; any other is a navigation the host decides about.
    private void ActivateLink(ScriptNode link)
    {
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

        var document = link.OwnerDocument;
        var url = Uri.TryCreate(document.BaseAddress, href, out var resolved) ? resolved.AbsoluteUri : href;
        document.RequestNavigation(new ScriptNavigation(url, link.GetAttribute("target") ?? string.Empty, link.GetAttribute("rel") ?? string.Empty, (PeachBrackets.Dom.Element)link.DomNode));
    }
}
