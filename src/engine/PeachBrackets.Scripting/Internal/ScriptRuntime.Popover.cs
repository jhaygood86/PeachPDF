using System.Linq;
using Jint;
using Jint.Native;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // The Popover API is the DOM's own (show, hide, toggle, the events, the stacks, invokers and light dismiss); the script members are the faces of it.
    private void InstallPopoverApi()
    {
        PeachBrackets.Dom.Element El(JsValue self) => Sn(self).DomNode as PeachBrackets.Dom.Element ?? throw TypeError("Illegal invocation");
        JsValue WrapElement(JsValue self, PeachBrackets.Dom.Element? element) => element is null ? JsValue.Null : Wrap(Sn(self).OwnerDocument.Wrap(element));

        PeachBrackets.Dom.Element? SourceOf(JsValue options)
        {
            if (Js.IsNullish(options))
                return null;

            if (!options.IsObject())
                throw TypeError("The options argument is not an object.");

            var source = options.AsObject().Get("source");
            if (Js.IsNullish(source))
                return null;

            return source is NodeObject { Node.DomNode: PeachBrackets.Dom.Element element } ? element : throw TypeError("The 'source' member is not of type Element.");
        }

        Js.Accessor(Engine, ElementPrototype, "popover",
            self => El(self).Popover is { } kind ? Js.Str(kind) : JsValue.Null,
            (self, value) => El(self).Popover = value.Type == Jint.Runtime.Types.Null ? null : Js.AsText(value));
        Js.Method(Engine, ElementPrototype, "showPopover", 0, (self, args) =>
        {
            var source = SourceOf(Js.Arg(args, 0));
            Dom(() => { El(self).ShowPopover(source); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, ElementPrototype, "hidePopover", 0, (self, _) =>
        {
            Dom(() => { El(self).HidePopover(); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, ElementPrototype, "togglePopover", 0, (self, args) =>
        {
            bool? force = null;
            PeachBrackets.Dom.Element? source = null;
            var options = Js.Arg(args, 0);
            if (options.IsBoolean())
            {
                force = options.AsBoolean();
            }
            else if (!Js.IsNullish(options))
            {
                source = SourceOf(options);
                if (options.AsObject().Get("force") is { } given && !given.IsUndefined())
                    force = Jint.Runtime.TypeConverter.ToBoolean(given);
            }

            return Js.Bool(Dom(() => El(self).TogglePopover(force, source)));
        });
        Js.Accessor(Engine, ElementPrototype, "popoverTargetElement",
            self => WrapElement(self, El(self).PopoverTargetElement),
            (self, value) =>
            {
                if (value.Type == Jint.Runtime.Types.Null)
                    El(self).PopoverTargetElement = null;
                else
                    El(self).PopoverTargetElement = value is NodeObject { Node.DomNode: PeachBrackets.Dom.Element element } ? element : throw TypeError("The provided value is not of type 'Element'.");
            });
        Js.Accessor(Engine, ElementPrototype, "popoverTargetAction", self => Js.Str(El(self).PopoverTargetAction), (self, value) => El(self).PopoverTargetAction = Js.AsText(value));
    }

    private void InstallPopover()
    {
        var native = Js.NewObject(Engine);
        InstallPopoverApi();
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
