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
