using Jint;
using Jint.Native;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // Web Storage's items, held by the runtime of the top document and kept by the kind of storage and the origin that owns them: every document of an origin in the page
    // sees the same ones (the same-origin frames of a page share localStorage, and also sessionStorage, which belongs to the top-level browsing context).
    private readonly Dictionary<(string Kind, string Origin), List<KeyValuePair<string, string>>> _webStorage = [];

    private JsValue StoreOperation(JsValue[] args)
    {
        var operation = Js.AsText(Js.Arg(args, 0));
        var kind = Js.AsText(Js.Arg(args, 1));
        if (PageOrigin.Opaque)
            throw DomError("SecurityError", $"Failed to read the '{kind}' property from 'Window': Access is denied for this document.");

        if (operation == "check")
            return JsValue.Undefined;

        var all = TopRuntime._webStorage;
        if (!all.TryGetValue((kind, PageOrigin.Serialized), out var items))
            all[(kind, PageOrigin.Serialized)] = items = [];

        var key = Js.Arg(args, 2).IsUndefined() ? string.Empty : Js.AsText(Js.Arg(args, 2));
        var at = items.FindIndex(item => item.Key == key);
        switch (operation)
        {
            case "has":
                return Js.Bool(at >= 0);
            case "get":
                return at >= 0 ? Js.Str(items[at].Value) : JsValue.Undefined;
            case "set":
                var pair = new KeyValuePair<string, string>(key, Js.AsText(Js.Arg(args, 3)));
                if (at >= 0)
                    items[at] = pair;
                else
                    items.Add(pair);

                return JsValue.Undefined;
            case "remove":
                if (at >= 0)
                    items.RemoveAt(at);

                return JsValue.Undefined;
            case "clear":
                items.Clear();
                return JsValue.Undefined;
            case "keys":
                return Js.Array(Engine, [.. items.Select(item => (JsValue)Js.Str(item.Key))]);
            case "length":
                return Js.Num(items.Count);
            default:
                return JsValue.Undefined;
        }
    }
}
