using Jint;
using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.Navigation;
using System;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// <c>window.open</c>, <c>window.opener</c>, <c>window.close()</c> and <c>window.closed</c> over the document's <see cref="BrowsingContext"/>: the engine decides which context a name means
/// and whether a sandbox allows a popup; this binds the result to the script's windows.
/// </summary>
internal sealed partial class ScriptRuntime
{
    private void InstallWindowOpening(ObjectInstance global)
    {
        var context = Services.BrowsingContext;
        context.Owner = this;

        Js.Method(Engine, global, "open", 0, (_, args) =>
        {
            var address = args.Length > 0 && !args[0].IsUndefined() ? Js.AsText(args[0]) : string.Empty;
            if (address.Length > 0)
                RequireValidUrl(address);

            var target = args.Length > 1 && !args[1].IsUndefined() ? Js.AsText(args[1]) : "_blank";
            var features = args.Length > 2 && !args[2].IsUndefined() ? Js.AsText(args[2]) : string.Empty;
            var noOpener = features.Split([',', ' ', '\t', '\n', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Any(token => token.Split('=')[0].Trim().ToLowerInvariant() is "noopener" or "noreferrer");

            Uri? resolved = null;
            if (address.Length > 0 && Services.BaseUri is { } baseUri && Uri.TryCreate(baseUri, address, out var made) && made.Scheme != "javascript")
                resolved = made;
            else if (address.Length > 0 && Uri.TryCreate(address, UriKind.Absolute, out var absolute) && absolute.Scheme != "javascript")
                resolved = absolute;

            // A name of a window that exists navigates that window and answers with it.
            if (target.Length > 0 && !target.StartsWith('_') && context.ChooseNavigable(target) is { } existing)
            {
                if (resolved is not null)
                    context.Navigate(target, resolved, userActivated: false);

                return WindowOf(existing);
            }

            var name = target.StartsWith('_') ? string.Empty : target;
            var noReferrer = features.Split([',', ' ', '\t', '\n', ';'], StringSplitOptions.RemoveEmptyEntries).Any(token => token.Split('=')[0].Trim().ToLowerInvariant() == "noreferrer");
            var opened = context.OpenAuxiliary(name, resolved, noOpener);
            if (opened is null)
                return JsValue.Null;

            // A host that shows the windows pages open loads and paints the popup itself; without one the popup is a document of the engine that the opener's script can use.
            if (CanRunPopups && !context.HasAuxiliaryOpenedHandler && ShowInPopup(opened, resolved, noReferrer))
                return noOpener ? JsValue.Null : PopupProxyOf(opened);

            return WindowOf(opened);
        });

        InstallOriginProperties(global);

        Js.Method(Engine, global, "close", 0, (_, _) =>
        {
            // A window the opener's engine drives says it is leaving and is not played any more.
            if (context.Close() && _popupHost is { } host)
            {
                host._frameRuntimes.Remove(this);
                UnloadPage(navigating: false);
            }

            return JsValue.Undefined;
        });
        // Replaceable in effect: a page that declares its own variable called closed must keep it (the setter turns the property into the page's value).
        Js.Accessor(Engine, global, "closed", _ => Js.Bool(context.IsClosed), (_, value) => Js.Value(global, "closed", value));

        if (context.IsAuxiliary)
            Js.Value(global, "name", Js.Str(context.Name));

        // The page that opened this one, as far as its own window may be reached from here: a window of another origin is the walled stand-in.
        Js.Accessor(Engine, global, "opener", _ =>
        {
            if (context.Opener is not { IsClosed: false, Owner: ScriptRuntime opener })
                return JsValue.Null;

            var window = (ObjectInstance)CrossConvert(opener.Engine.Global, opener, this);
            return ScriptOrigin.Same(opener.PageOrigin, PageOrigin) ? window : CrossOriginWindow(window);
        }, (_, value) => Js.Value(global, "opener", value));
    }

    // The window of a context: a frame or window this runtime's engine can reach, or, for a window opened for the host to fill, a stand-in that knows its name, address and whether it was closed.
    private JsValue WindowOf(BrowsingContext target, bool standIn = false)
    {
        if (!standIn && target.IsAuxiliary && target.Owner is ScriptRuntime)
            return PopupProxyOf(target);

        if (!standIn && target.Owner is ScriptRuntime runtime)
        {
            var window = (ObjectInstance)CrossConvert(runtime.Engine.Global, runtime, this);
            return ScriptOrigin.Same(runtime.PageOrigin, PageOrigin) ? window : CrossOriginWindow(window);
        }

        var stand = Js.NewObject(Engine);
        Js.Accessor(Engine, stand, "closed", _ => Js.Bool(target.IsClosed));
        Js.Accessor(Engine, stand, "name", _ => Js.Str(target.Name));
        Js.Accessor(Engine, stand, "opener", _ => target.Opener is null ? JsValue.Null : Engine.Global);
        Js.Method(Engine, stand, "close", 0, (_, _) =>
        {
            target.Close();
            return JsValue.Undefined;
        });
        foreach (var no in new[] { "focus", "blur", "postMessage" })
            Js.Method(Engine, stand, no, 0, (_, _) => JsValue.Undefined);

        var place = Js.NewObject(Engine);
        Js.Accessor(Engine, place, "href", _ => Js.Str(target.Address?.AbsoluteUri ?? "about:blank"));
        Js.Value(stand, "location", place);
        return stand;
    }
}
