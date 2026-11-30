using System.Linq;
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
        InstallFocus();
        // The form owner and the elements of a form are the DOM's own.
        Js.Method(Engine, native, "formOwner", 1, (_, args) =>
            Sn(Js.Arg(args, 0)).DomNode is PeachBrackets.Dom.Element { Form: { } form } ? Wrap(Sn(Js.Arg(args, 0)).OwnerDocument.Wrap(form)) : JsValue.Null);
        Js.Method(Engine, native, "formElements", 1, (_, args) =>
            Sn(Js.Arg(args, 0)).DomNode is PeachBrackets.Dom.Element form
                ? Js.Array(Engine, [.. form.FormElements.Select(each => (JsValue)Wrap(Sn(Js.Arg(args, 0)).OwnerDocument.Wrap(each)))])
                : Js.Array(Engine, []));
        Js.Method(Engine, native, "isModal", 1, (_, args) => Js.Bool(Sn(Js.Arg(args, 0)).DomNode is PeachBrackets.Dom.Element { IsModalDialog: true }));
        Engine.Invoke(Engine.Evaluate(PopoverScripts.Dataset), JsValue.Undefined, [Engine.Global]);
        InstallCssom();
        InstallFormState(native);
        InstallFormValidity(native);
        InstallTextSelection(native);
        Engine.Invoke(Engine.Evaluate(FormScripts.Source), JsValue.Undefined, [native, Engine.Global]);
        Js.Method(Engine, native, "fire", 4, (_, args) =>
        {
            var ev = CreateEvent(Js.AsText(Js.Arg(args, 1)), Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 2)), Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 3)));
            ev.Trusted = true;
            return Js.Bool(DispatchEvent((TargetObject)Js.Arg(args, 0), ev));
        });
        Engine.Invoke(Engine.Evaluate(PopoverScripts.Source), JsValue.Undefined, [native, Engine.Global]);
    }

    // Focus: the DOM's own (the focusable-area rules, the focus and blur events, activeElement and autofocus); the script objects are the faces of it.
    private void InstallFocus()
    {
        Js.Method(Engine, ElementPrototype, "focus", 0, (self, _) =>
        {
            if (Sn(self).DomNode is PeachBrackets.Dom.Element element)
                element.Focus();
            return JsValue.Undefined;
        });
        Js.Method(Engine, ElementPrototype, "blur", 0, (self, _) =>
        {
            if (Sn(self).DomNode is PeachBrackets.Dom.Element element)
                element.Blur();
            return JsValue.Undefined;
        });
        Js.Accessor(Engine, DocumentPrototype, "activeElement", self => D(self).Dom.ActiveElement is { } active ? Wrap(D(self).Wrap(active)) : JsValue.Null);
        Js.Accessor(Engine, ShadowRootPrototype, "activeElement", self =>
            Sn(self).DomNode is PeachBrackets.Dom.ShadowRoot { ActiveElement: { } active } ? Wrap(Sn(self).OwnerDocument.Wrap(active)) : JsValue.Null);
    }

    // HTMLDialogElement: show, showModal, close, requestClose and returnValue, which are the DOM's own.
    private void InstallDialog(Jint.Native.Object.ObjectInstance prototype)
    {
        PeachBrackets.Dom.Element Dialog(JsValue self) => Sn(self).DomNode as PeachBrackets.Dom.Element ?? throw TypeError("Illegal invocation");

        Js.Method(Engine, prototype, "show", 0, (self, _) => { Dom(() => { Dialog(self).Show(); return 0; }); return JsValue.Undefined; });
        Js.Method(Engine, prototype, "showModal", 0, (self, _) => { Dom(() => { Dialog(self).ShowModal(); return 0; }); return JsValue.Undefined; });
        Js.Method(Engine, prototype, "close", 0, (self, args) =>
        {
            var value = Jint.JsValueExtensions.IsUndefined(Js.Arg(args, 0)) ? null : Js.AsText(args[0]);
            Dom(() => { Dialog(self).Close(value); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, prototype, "requestClose", 0, (self, args) =>
        {
            var value = Jint.JsValueExtensions.IsUndefined(Js.Arg(args, 0)) ? null : Js.AsText(args[0]);
            Dom(() => { Dialog(self).RequestClose(value); return 0; });
            return JsValue.Undefined;
        });
        Js.Accessor(Engine, prototype, "returnValue", self => Js.Str(Dialog(self).ReturnValue), (self, value) => Dialog(self).ReturnValue = Js.AsText(value));
    }
}
