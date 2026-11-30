using System.Linq;
using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.Dom;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // The value, checkedness and selectedness of the form controls are the DOM's own; the script properties are faces of them.
    private void InstallFormState(ObjectInstance native)
    {
        Element E(JsValue value) => Sn(value).DomNode as Element ?? throw TypeError("Illegal invocation");
        JsValue Face(JsValue self, Element element) => Wrap(Sn(self).OwnerDocument.Wrap(element));

        Js.Method(Engine, native, "value", 1, (_, args) => Js.Str(E(Js.Arg(args, 0)).Value));
        Js.Method(Engine, native, "setValue", 2, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            var value = Js.Arg(args, 1).Type == Jint.Runtime.Types.Null ? string.Empty : Js.AsText(Js.Arg(args, 1));
            Dom(() => { element.Value = value; return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, native, "defaultValue", 1, (_, args) => Js.Str(E(Js.Arg(args, 0)).DefaultValue));
        Js.Method(Engine, native, "setDefaultValue", 2, (_, args) => { E(Js.Arg(args, 0)).DefaultValue = Js.AsText(Js.Arg(args, 1)); return JsValue.Undefined; });
        Js.Method(Engine, native, "checked", 1, (_, args) => Js.Bool(E(Js.Arg(args, 0)).Checked));
        Js.Method(Engine, native, "setChecked", 2, (_, args) => { E(Js.Arg(args, 0)).Checked = Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 1)); return JsValue.Undefined; });
        Js.Method(Engine, native, "valueAsNumber", 1, (_, args) => Js.Num(E(Js.Arg(args, 0)).ValueAsNumber));
        Js.Method(Engine, native, "setValueAsNumber", 2, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            var number = Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 1));
            if (double.IsInfinity(number))
                throw TypeError("The provided double value is non-finite.");
            Dom(() => { element.ValueAsNumber = number; return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, native, "selected", 1, (_, args) => Js.Bool(E(Js.Arg(args, 0)).Selected));
        Js.Method(Engine, native, "setSelected", 2, (_, args) => { E(Js.Arg(args, 0)).Selected = Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 1)); return JsValue.Undefined; });
        Js.Method(Engine, native, "selectedIndex", 1, (_, args) => Js.Num(E(Js.Arg(args, 0)).SelectedIndex));
        Js.Method(Engine, native, "setSelectedIndex", 2, (_, args) => { E(Js.Arg(args, 0)).SelectedIndex = (int)Jint.Runtime.TypeConverter.ToInt32(Js.Arg(args, 1)); return JsValue.Undefined; });
        Js.Method(Engine, native, "options", 1, (self, args) => Js.Array(Engine, [.. E(Js.Arg(args, 0)).Options.Select(each => Face(Js.Arg(args, 0), each))]));
        Js.Method(Engine, native, "selectedOptions", 1, (self, args) => Js.Array(Engine, [.. E(Js.Arg(args, 0)).SelectedOptions.Select(each => Face(Js.Arg(args, 0), each))]));
        Js.Method(Engine, native, "optionText", 1, (_, args) => Js.Str(E(Js.Arg(args, 0)).OptionLabelText));
        Js.Method(Engine, native, "optionIndex", 1, (_, args) => Js.Num(E(Js.Arg(args, 0)).OptionIndex));
        Js.Method(Engine, native, "radioGroup", 1, (_, args) => Js.Array(Engine, [.. E(Js.Arg(args, 0)).RadioGroup().Select(each => Face(Js.Arg(args, 0), each))]));
        Js.Method(Engine, native, "inputType", 1, (_, args) => Js.Str(E(Js.Arg(args, 0)).InputType));
    }
}

internal sealed partial class ScriptRuntime
{
    // Constraint validation is the DOM's own; ValidityState and the control methods are faces of it.
    private void InstallFormValidity(Jint.Native.Object.ObjectInstance native)
    {
        PeachBrackets.Dom.Element E(JsValue value) => Sn(value).DomNode as PeachBrackets.Dom.Element ?? throw TypeError("Illegal invocation");

        Js.Method(Engine, native, "validity", 2, (_, args) =>
        {
            var validity = E(Js.Arg(args, 0)).Validity;
            return Js.Bool(Js.AsText(Js.Arg(args, 1)) switch
            {
                "valueMissing" => validity.ValueMissing,
                "typeMismatch" => validity.TypeMismatch,
                "patternMismatch" => validity.PatternMismatch,
                "tooLong" => validity.TooLong,
                "tooShort" => validity.TooShort,
                "rangeUnderflow" => validity.RangeUnderflow,
                "rangeOverflow" => validity.RangeOverflow,
                "stepMismatch" => validity.StepMismatch,
                "badInput" => validity.BadInput,
                "customError" => validity.CustomError,
                _ => validity.Valid,
            });
        });
        Js.Method(Engine, native, "willValidate", 1, (_, args) => Js.Bool(E(Js.Arg(args, 0)).WillValidate));
        Js.Method(Engine, native, "validationMessage", 1, (_, args) => Js.Str(E(Js.Arg(args, 0)).ValidationMessage));
        Js.Method(Engine, native, "checkValidity", 1, (_, args) => { var element = E(Js.Arg(args, 0)); return Js.Bool(Dom(() => element.CheckValidity())); });
        Js.Method(Engine, native, "setCustomValidity", 2, (_, args) => { E(Js.Arg(args, 0)).SetCustomValidity(Js.AsText(Js.Arg(args, 1))); return JsValue.Undefined; });
        Js.Method(Engine, native, "step", 3, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            var requested = Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 1));
            var count = double.IsNaN(requested) ? 0 : (int)System.Math.Clamp(requested, int.MinValue, int.MaxValue);
            var up = Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 2)) > 0;
            Dom(() => { if (up) element.StepUp(count); else element.StepDown(count); return 0; });
            return JsValue.Undefined;
        });
    }
}

internal sealed partial class ScriptRuntime
{
    // The text selection of a text control is the DOM's own.
    private void InstallTextSelection(Jint.Native.Object.ObjectInstance native)
    {
        PeachBrackets.Dom.Element E(JsValue value) => Sn(value).DomNode as PeachBrackets.Dom.Element ?? throw TypeError("Illegal invocation");

        Js.Method(Engine, native, "selection", 2, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            return (int)Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 1)) switch
            {
                0 => element.SelectionStart is { } start ? Js.Num(start) : JsValue.Null,
                1 => element.SelectionEnd is { } end ? Js.Num(end) : JsValue.Null,
                _ => Js.Str(element.SelectionDirection),
            };
        });
        Js.Method(Engine, native, "setSelection", 3, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            var which = (int)Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 1));
            var value = Js.Arg(args, 2);
            Dom(() =>
            {
                switch (which)
                {
                    case 0: element.SelectionStart = (int)Jint.Runtime.TypeConverter.ToNumber(value); break;
                    case 1: element.SelectionEnd = (int)Jint.Runtime.TypeConverter.ToNumber(value); break;
                    default: element.SelectionDirection = Js.AsText(value); break;
                }

                return 0;
            });
            return JsValue.Undefined;
        });
        Js.Method(Engine, native, "selectText", 1, (_, args) => { E(Js.Arg(args, 0)).SelectText(); return JsValue.Undefined; });
        Js.Method(Engine, native, "setSelectionRange", 4, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            var start = (int)Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 1));
            var end = (int)Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 2));
            var direction = Js.AsText(Js.Arg(args, 3));
            Dom(() => { element.SetSelectionRange(start, end, direction); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, native, "setRangeText", 6, (_, args) =>
        {
            var element = E(Js.Arg(args, 0));
            var replacement = Js.AsText(Js.Arg(args, 1));
            var ranged = Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 2));
            var start = (int)Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 3));
            var end = (int)Jint.Runtime.TypeConverter.ToNumber(Js.Arg(args, 4));
            var mode = Js.AsText(Js.Arg(args, 5)) switch
            {
                "select" => PeachBrackets.Dom.SelectionMode.Select,
                "start" => PeachBrackets.Dom.SelectionMode.Start,
                "end" => PeachBrackets.Dom.SelectionMode.End,
                _ => PeachBrackets.Dom.SelectionMode.Preserve,
            };
            Dom(() =>
            {
                if (ranged)
                    element.SetRangeText(replacement, start, end, mode);
                else
                    element.SetRangeText(replacement);
                return 0;
            });
            return JsValue.Undefined;
        });
    }
}
