using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

internal sealed class FormControlState
{
    public string Value = string.Empty;
    public bool Dirty;
    public bool Checked;
    public bool CheckedDirty;
    public bool Selected;
    public bool SelectedDirty;
    public string Custom = string.Empty;
    public int SelectionStart;
    public int SelectionEnd;
    public string SelectionDirection = "none";

    public FormControlState Copy() => (FormControlState)MemberwiseClone();
}

public partial class Element
{
    private FormControlState? _formState;

    private FormControlState FormState => _formState ??= new FormControlState();

    private bool Is(string localName) => IsHtmlElement && LocalName == localName;

    /// <summary>For an <c>input</c> element, its type (the standard's <c>type</c> state): the lower-cased <c>type</c> attribute when it names a type, else <c>text</c>.</summary>
    public string InputType => Is("input") ? FormValues.InputTypeOf(GetAttribute("type")) : string.Empty;

    // ----------------------------------------------------------------- value

    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string CollapseSpace(string text) => string.Join(' ', text.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries));

    private string InputValueFor(string type)
    {
        if (FormValues.IsValueMode(type))
        {
            var value = _formState is { Dirty: true } state ? state.Value : FormValues.Sanitize(type, GetAttribute("value") ?? string.Empty);
            return type == "range" ? ClampRange(value) : value;
        }

        return type switch
        {
            "checkbox" or "radio" => GetAttribute("value") ?? "on",
            "file" => string.Empty,
            _ => GetAttribute("value") ?? string.Empty,
        };
    }

    private (double Min, double Max) RangeBounds()
    {
        var min = FormValues.ParseFloat(GetAttribute("min") ?? string.Empty) ?? 0;
        var max = FormValues.ParseFloat(GetAttribute("max") ?? string.Empty) ?? 100;
        return (min, Math.Max(max, min));
    }

    private string ClampRange(string value)
    {
        var (min, max) = RangeBounds();
        if (FormValues.ParseFloat(value) is not { } number)
        {
            return FormValues.NumberToString(max < min ? min : min + (max - min) / 2);
        }

        number = Math.Min(Math.Max(number, min), max);
        if (StepInfo("range") is { } step && step.Scaled > 0)
        {
            var snapped = step.Base + Math.Round((number - step.Base) / step.Scaled, MidpointRounding.AwayFromZero) * step.Scaled;
            if (snapped > max)
            {
                snapped -= step.Scaled;
            }

            if (snapped < min)
            {
                snapped += step.Scaled;
            }

            number = snapped;
        }

        return FormValues.NumberToString(double.Parse(number.ToString("G15", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The step base and the step in the units of <see cref="FormValues.ToNumber"/>, or null for <c>step="any"</c> and for a type with no step.</summary>
    internal (double Base, double Scaled)? StepInfo(string type)
    {
        double scale, defaultStep;
        switch (type)
        {
            case "number" or "range": scale = 1; defaultStep = 1; break;
            case "date": scale = 86400000; defaultStep = 1; break;
            case "month": scale = 1; defaultStep = 1; break;
            case "week": scale = 604800000; defaultStep = 1; break;
            case "time" or "datetime-local": scale = 1000; defaultStep = 60; break;
            default: return null;
        }

        var attribute = GetAttribute("step");
        if (attribute is not null && string.Equals(attribute, "any", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var step = attribute is null ? null : FormValues.ParseFloat(attribute);
        if (step is null or <= 0)
        {
            step = defaultStep;
        }

        var origin = FormValues.ToNumber(type, GetAttribute("min") ?? string.Empty)
            ?? FormValues.ToNumber(type, GetAttribute("value") ?? string.Empty)
            ?? (type == "week" ? -259200000 : 0);
        return (origin, step.Value * scale);
    }

    /// <summary>The value of a form control (the standard's <c>value</c>): the text of an <c>input</c> or <c>textarea</c>, the value of the first selected option of a <c>select</c>, the value of an <c>option</c>. Setting it follows the standard's value mode of the control: the text is sanitized for the input type, a <c>select</c> picks the first option with that value.</summary>
    /// <exception cref="DomException">a file input is set to anything but the empty string (<see cref="DomException.InvalidStateError"/>), or the element has no value</exception>
    public string Value
    {
        get
        {
            if (Is("input"))
            {
                return InputValueFor(InputType);
            }

            if (Is("textarea"))
            {
                return _formState is { Dirty: true } state ? state.Value : TextAreaDefaultValue;
            }

            if (Is("select"))
            {
                return SelectedOptions.FirstOrDefault()?.Value ?? string.Empty;
            }

            if (Is("option"))
            {
                return GetAttribute("value") ?? OptionText;
            }

            if (Is("button") || Is("data") || Is("li") || Is("meter") || Is("progress") || Is("param"))
            {
                return GetAttribute("value") ?? string.Empty;
            }

            throw new DomException(DomException.NotSupportedError, "The element has no value.");
        }

        set
        {
            value ??= string.Empty;
            if (Is("input"))
            {
                var type = InputType;
                if (FormValues.IsValueMode(type))
                {
                    var before = Value;
                    var state = FormState;
                    state.Value = FormValues.Sanitize(type, value);
                    state.Dirty = true;
                    MoveSelectionToEndIfChanged(before);
                }
                else if (type == "file")
                {
                    if (value.Length != 0)
                    {
                        throw new DomException(DomException.InvalidStateError, "This input element accepts a filename, which may only be programmatically set to the empty string.");
                    }
                }
                else
                {
                    SetAttribute("value", value);
                }
            }
            else if (Is("textarea"))
            {
                var before = Value;
                var state = FormState;
                state.Value = NormalizeNewlines(value);
                state.Dirty = true;
                MoveSelectionToEndIfChanged(before);
            }
            else if (Is("select"))
            {
                var found = false;
                foreach (var option in Options)
                {
                    var state = option.FormState;
                    state.SelectedDirty = true;
                    state.Selected = !found && option.Value == value;
                    found |= state.Selected;
                }

                OwnerDocument?.NoteChanged();
            }
            else if (Is("option") || Is("button") || Is("data") || Is("li") || Is("meter") || Is("progress") || Is("param"))
            {
                SetAttribute("value", value);
            }
            else
            {
                throw new DomException(DomException.NotSupportedError, "The element has no value.");
            }
        }
    }

    private string TextAreaDefaultValue => NormalizeNewlines(TextContent ?? string.Empty);

    /// <summary>For an <c>input</c> or <c>textarea</c>, the value it has with no change made to it (the standard's <c>defaultValue</c>): the <c>value</c> attribute of an input, the text content of a textarea.</summary>
    public string DefaultValue
    {
        get => Is("textarea") ? TextAreaDefaultValue : GetAttribute("value") ?? string.Empty;
        set
        {
            if (Is("textarea"))
            {
                TextContent = value ?? string.Empty;
            }
            else
            {
                SetAttribute("value", value ?? string.Empty);
            }
        }
    }

    // ----------------------------------------------------------------- checkedness

    /// <summary>For a <c>checkbox</c> or <c>radio</c> input, whether it is checked (the standard's <c>checkedness</c>). Checking a radio unchecks the rest of its group.</summary>
    public bool Checked
    {
        get => _formState is { CheckedDirty: true } state ? state.Checked : HasAttribute("checked");
        set
        {
            var state = FormState;
            state.CheckedDirty = true;
            state.Checked = value;
            if (value && Is("input") && InputType == "radio")
            {
                foreach (var other in RadioGroup())
                {
                    var otherState = other.FormState;
                    otherState.CheckedDirty = true;
                    otherState.Checked = false;
                }
            }

            OwnerDocument?.NoteChanged();
        }
    }

    /// <summary>For an <c>input</c>, whether the <c>checked</c> attribute is present (the standard's <c>defaultChecked</c>).</summary>
    public bool DefaultChecked
    {
        get => HasAttribute("checked");
        set
        {
            if (value)
            {
                SetAttribute("checked", string.Empty);
            }
            else
            {
                RemoveAttribute("checked");
            }
        }
    }

    /// <summary>The other radio buttons of this one's group: the same name, form owner and tree, in tree order.</summary>
    public IReadOnlyList<Element> RadioGroup()
    {
        var name = GetAttribute("name");
        if (string.IsNullOrEmpty(name) || !Is("input") || InputType != "radio")
        {
            return [];
        }

        IReadOnlyList<Element> candidates = GetRootNode() switch
        {
            Document document => document.QuerySelectorAll("input"),
            DocumentFragment fragment => fragment.QuerySelectorAll("input"),
            Element element => element.QuerySelectorAll("input"),
            _ => [],
        };

        var owner = Form;
        return [.. candidates.Where(each => !ReferenceEquals(each, this) && each.InputType == "radio" && each.GetAttribute("name") == name && ReferenceEquals(each.Form, owner))];
    }

    // ----------------------------------------------------------------- numbers

    private static bool HasNumber(string type) => type is "date" or "month" or "week" or "time" or "datetime-local" or "number" or "range";

    /// <summary>For an input of a type that stands for a number or a point in time, the number its value stands for (<see cref="FormValues.ToNumber"/>), or NaN when it has none or the type has no number (the standard's <c>valueAsNumber</c>). Setting it writes the value; NaN clears it.</summary>
    /// <exception cref="DomException">the input's type has no number (<see cref="DomException.InvalidStateError"/>)</exception>
    public double ValueAsNumber
    {
        get => Is("input") && HasNumber(InputType) && FormValues.ToNumber(InputType, Value) is { } number ? number : double.NaN;
        set
        {
            if (!Is("input") || !HasNumber(InputType))
            {
                throw new DomException(DomException.InvalidStateError, "This input element does not support Number values.");
            }

            if (double.IsNaN(value))
            {
                Value = string.Empty;
                return;
            }

            if (double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The provided double value is non-finite.");
            }

            Value = FormValues.FromNumber(InputType, value);
        }
    }

    // ----------------------------------------------------------------- select and option

    private string OptionText => CollapseSpace(TextContent ?? string.Empty);

    /// <summary>For a <c>select</c>, its options in tree order (the standard's <c>options</c>): the <c>option</c> children and those of its <c>optgroup</c> children.</summary>
    public IReadOnlyList<Element> Options
    {
        get
        {
            if (!Is("select"))
            {
                return [];
            }

            var list = new List<Element>();
            foreach (var child in ChildNodes.OfType<Element>())
            {
                if (child.Is("option"))
                {
                    list.Add(child);
                }
                else if (child.Is("optgroup"))
                {
                    list.AddRange(child.ChildNodes.OfType<Element>().Where(each => each.Is("option")));
                }
            }

            return list;
        }
    }

    private bool OptionDisabled => HasAttribute("disabled") || (ParentNode is Element parent && parent.Is("optgroup") && parent.HasAttribute("disabled"));

    private bool Multiple => HasAttribute("multiple");

    private int DisplaySize => int.TryParse(GetAttribute("size"), out var size) && size > 0 ? size : (Multiple ? 4 : 1);

    /// <summary>For a <c>select</c>, the options that are selected (the standard's <c>selectedOptions</c>), applying the rules a single-choice list follows: the last selected option wins, and a drop-down with none selected selects its first enabled option.</summary>
    public IReadOnlyList<Element> SelectedOptions
    {
        get
        {
            if (!Is("select"))
            {
                return [];
            }

            var options = Options;
            var picked = options.Where(each => each.Selected).ToList();
            if (!Multiple)
            {
                if (picked.Count > 1)
                {
                    picked = [picked[^1]];
                }
                else if (picked.Count == 0 && DisplaySize == 1 && options.FirstOrDefault(each => !each.OptionDisabled) is { } first)
                {
                    picked = [first];
                }
            }

            return picked;
        }
    }

    /// <summary>For a <c>select</c>, the index of its first selected option, or -1 (the standard's <c>selectedIndex</c>).</summary>
    public int SelectedIndex
    {
        get
        {
            var selected = SelectedOptions.FirstOrDefault();
            return selected is null ? -1 : Options.ToList().IndexOf(selected);
        }

        set
        {
            var options = Options;
            for (var i = 0; i < options.Count; i++)
            {
                var state = options[i].FormState;
                state.SelectedDirty = true;
                state.Selected = i == value;
            }

            OwnerDocument?.NoteChanged();
        }
    }

    /// <summary>For an <c>option</c>, whether it is selected (the standard's <c>selectedness</c>). Selecting one in a single-choice <c>select</c> unselects the rest.</summary>
    public bool Selected
    {
        get => _formState is { SelectedDirty: true } state ? state.Selected : HasAttribute("selected");
        set
        {
            var state = FormState;
            state.SelectedDirty = true;
            state.Selected = value;
            if (value && Is("option") && ClosestSelect() is { } select && !select.Multiple)
            {
                foreach (var other in select.Options.Where(each => !ReferenceEquals(each, this)))
                {
                    var otherState = other.FormState;
                    otherState.SelectedDirty = true;
                    otherState.Selected = false;
                }
            }

            OwnerDocument?.NoteChanged();
        }
    }

    private Element? ClosestSelect()
    {
        for (var node = ParentElement; node is not null; node = node.ParentElement)
        {
            if (node.Is("select"))
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>For an <c>option</c>, its text with white space collapsed (the standard's <c>text</c>).</summary>
    public string OptionLabelText => Is("option") ? OptionText : string.Empty;

    /// <summary>For an <c>option</c>, its position in its <c>select</c>'s options, or 0 when it is in none.</summary>
    public int OptionIndex => Is("option") && ClosestSelect() is { } select ? Math.Max(select.Options.ToList().IndexOf(this), 0) : 0;

    // ----------------------------------------------------------------- changing the type of an input

    // Called after an attribute changed: a new type of an input follows the standard's rules for the value and the checkedness.
    private void FormAttributeChanged(Attr attribute, string? oldValue)
    {
        if (!Is("input") || attribute.LocalName != "type" || attribute.NamespaceURI is not null)
        {
            return;
        }

        var oldType = FormValues.InputTypeOf(oldValue);
        var newType = InputType;
        if (oldType == newType)
        {
            return;
        }

        var state = FormState;
        var oldMode = FormValues.IsValueMode(oldType);
        var newMode = FormValues.IsValueMode(newType);
        if (oldMode && !newMode)
        {
            var carried = state.Dirty ? state.Value : FormValues.Sanitize(oldType, GetAttribute("value") ?? string.Empty);
            if (carried.Length != 0)
            {
                SetAttribute("value", carried);
            }

            state.Dirty = false;
        }
        else if (!oldMode && newMode)
        {
            state.Dirty = false;
        }
        else if (oldMode && newMode && state.Dirty)
        {
            state.Value = FormValues.Sanitize(newType, state.Value);
        }

        var length = Value.Length;
        state.SelectionStart = Math.Min(state.SelectionStart, length);
        state.SelectionEnd = Math.Min(state.SelectionEnd, length);
    }

    private void CopyFormStateTo(Element copy)
    {
        if (_formState is not null)
        {
            // The cloning steps copy the value and the checkedness with their dirty flags; the selection and a custom validity message belong to the one element.
            var state = _formState.Copy();
            state.SelectionStart = state.SelectionEnd = 0;
            state.SelectionDirection = "none";
            state.Custom = string.Empty;
            copy._formState = state;
        }
    }
}
