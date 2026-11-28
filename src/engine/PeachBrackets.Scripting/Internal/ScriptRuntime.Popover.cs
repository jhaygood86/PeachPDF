using Jint.Native;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // The Popover API: script over the DOM, with the one native it cannot do itself (the showing state that :popover-open matches).
    private void InstallPopover()
    {
        var native = Js.NewObject(Engine);
        Js.Method(Engine, native, "setOpen", 2, (_, args) =>
        {
            Sn(Js.Arg(args, 0)).IsPopoverOpen = Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 1));
            return JsValue.Undefined;
        });
        // The element that has the focus matches :focus in the style a script reads.
        Js.Method(Engine, native, "setFocused", 1, (_, args) =>
        {
            Document.FocusedElement = Js.Arg(args, 0) is JsNull or JsUndefined ? null : Sn(Js.Arg(args, 0));
            return JsValue.Undefined;
        });
        Engine.Invoke(Engine.Evaluate(PopoverScripts.Focus), JsValue.Undefined, [Engine.Global, native]);
        Engine.Invoke(Engine.Evaluate(PopoverScripts.Dataset), JsValue.Undefined, [Engine.Global]);
        Js.Method(Engine, native, "setAdopted", 2, (_, args) =>
        {
            var texts = new System.Collections.Generic.List<string>();
            if (Js.Arg(args, 1) is Jint.Native.Object.ObjectInstance list)
            {
                var count = (int)Jint.Runtime.TypeConverter.ToNumber(list.Get("length"));
                for (var i = 0; i < count; i++)
                    texts.Add(Js.AsText(list.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            }

            Sn(Js.Arg(args, 0)).SetAdoptedStyleSheets(texts);
            return JsValue.Undefined;
        });
        Engine.Invoke(Engine.Evaluate(AdoptedSheetScripts.Source), JsValue.Undefined, [Engine.Global, native]);
        Engine.Invoke(Engine.Evaluate(FormScripts.Source), JsValue.Undefined, [native, Engine.Global]);
        Js.Method(Engine, native, "fire", 4, (_, args) =>
        {
            var ev = CreateEvent(Js.AsText(Js.Arg(args, 1)), Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 2)), Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 3)));
            ev.IsTrusted = true;
            return Js.Bool(DispatchEvent((TargetObject)Js.Arg(args, 0), ev));
        });
        Engine.Invoke(Engine.Evaluate(PopoverScripts.Source), JsValue.Undefined, [native, Engine.Global]);
    }
}
