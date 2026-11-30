using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PeachBrackets.Dom;

/// <summary>The ways the value of a form control can fail the constraints it has (the standard's <c>ValidityState</c>). It reads the control as it is now.</summary>
public sealed class ValidityState
{
    private readonly Element _element;

    internal ValidityState(Element element) => _element = element;

    /// <summary>The control is required and has no value.</summary>
    public bool ValueMissing => _element.ValidityFlags().ValueMissing;

    /// <summary>The value is not an e-mail address or URL where the type needs one.</summary>
    public bool TypeMismatch => _element.ValidityFlags().TypeMismatch;

    /// <summary>The value does not match the <c>pattern</c> attribute.</summary>
    public bool PatternMismatch => _element.ValidityFlags().PatternMismatch;

    /// <summary>The value is longer than <c>maxlength</c> (only a value a user edited can be; never set here).</summary>
    public bool TooLong => _element.ValidityFlags().TooLong;

    /// <summary>The value is shorter than <c>minlength</c> (only a value a user edited can be; never set here).</summary>
    public bool TooShort => _element.ValidityFlags().TooShort;

    /// <summary>The value is below <c>min</c>.</summary>
    public bool RangeUnderflow => _element.ValidityFlags().RangeUnderflow;

    /// <summary>The value is above <c>max</c>.</summary>
    public bool RangeOverflow => _element.ValidityFlags().RangeOverflow;

    /// <summary>The value is not on a step from the step base.</summary>
    public bool StepMismatch => _element.ValidityFlags().StepMismatch;

    /// <summary>The user entered text the control cannot turn into a value (never set here: there is no user input at this level).</summary>
    public bool BadInput => false;

    /// <summary>A custom message was set with <see cref="Element.SetCustomValidity"/>.</summary>
    public bool CustomError => _element.ValidityFlags().CustomError;

    /// <summary>None of the other flags is set.</summary>
    public bool Valid => !_element.ValidityFlags().Any;
}

internal readonly record struct ValidityFlags(bool ValueMissing, bool TypeMismatch, bool PatternMismatch, bool TooLong, bool TooShort, bool RangeUnderflow, bool RangeOverflow, bool StepMismatch, bool CustomError)
{
    public bool Any => ValueMissing || TypeMismatch || PatternMismatch || TooLong || TooShort || RangeUnderflow || RangeOverflow || StepMismatch || CustomError;
}

public partial class Element
{
    private static readonly Regex EmailAddress = new(@"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$", RegexOptions.CultureInvariant);

    private ValidityState? _validity;

    private static string TrimSpace(string text) => text.Trim(' ', '\t', '\n', '\f', '\r');

    /// <summary>Whether the control is validated (the standard's <c>willValidate</c>): it is a button, input, select or textarea that is not disabled, not read-only where that matters, not a plain button and not in a <c>datalist</c>.</summary>
    public bool WillValidate => IsFormListed && !IsBarredFromValidation();

    private bool IsBarredFromValidation()
    {
        if (!(Is("input") || Is("button") || Is("select") || Is("textarea")) || HasAttribute("disabled"))
        {
            return true;
        }

        for (var parent = ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (parent.Is("datalist"))
            {
                return true;
            }

            if (parent.Is("fieldset") && parent.HasAttribute("disabled"))
            {
                var legend = parent.ChildNodes.OfType<Element>().FirstOrDefault(each => each.Is("legend"));
                if (legend is null || !legend.Contains(this))
                {
                    return true;
                }
            }
        }

        if (Is("button"))
        {
            var type = (GetAttribute("type") ?? string.Empty).ToLowerInvariant();
            return type is "reset" or "button";
        }

        if (Is("input"))
        {
            var type = InputType;
            if (type is "hidden" or "reset" or "button")
            {
                return true;
            }

            if (HasAttribute("readonly") && type is not ("checkbox" or "radio" or "range" or "color" or "file" or "submit" or "image"))
            {
                return true;
            }
        }

        return Is("textarea") && HasAttribute("readonly");
    }

    private bool Mutable => !HasAttribute("disabled") && !HasAttribute("readonly");

    /// <summary>The constraints the control's value fails (the standard's <c>validity</c>).</summary>
    public ValidityState Validity => _validity ??= new ValidityState(this);

    /// <summary>Marks the control as failing a constraint of its own, with a message (the standard's <c>setCustomValidity</c>); the empty string clears it.</summary>
    /// <param name="message">the message</param>
    public void SetCustomValidity(string message) => FormState.Custom = message ?? string.Empty;

    /// <summary>The message a user would be shown for the first constraint the control fails, or the empty string when it is valid or not validated.</summary>
    public string ValidationMessage
    {
        get
        {
            if (!WillValidate)
            {
                return string.Empty;
            }

            if (_formState is { Custom.Length: > 0 } state)
            {
                return state.Custom;
            }

            var flags = ValidityFlags();
            return flags.ValueMissing ? "Please fill out this field."
                : flags.TypeMismatch ? "Please enter a valid value."
                : flags.PatternMismatch ? "Please match the requested format."
                : flags.TooLong ? "Please shorten this text."
                : flags.TooShort ? "Please lengthen this text."
                : flags.RangeUnderflow ? "Value must be greater than or equal to the minimum."
                : flags.RangeOverflow ? "Value must be less than or equal to the maximum."
                : flags.StepMismatch ? "Please enter a valid value."
                : string.Empty;
        }
    }

    /// <summary>Checks the control (the standard's <c>checkValidity</c>); one that fails and is validated gets a cancelable <c>invalid</c> event. For a <c>form</c> element, checks every control it owns.</summary>
    /// <returns>true when it is valid or not validated</returns>
    public bool CheckValidity()
    {
        if (Is("form"))
        {
            var invalid = FormElements.Where(each => each.WillValidate && !each.Validity.Valid).ToList();
            foreach (var each in invalid)
            {
                each.DispatchTrustedEvent(new Event("invalid", new EventInit { Cancelable = true }));
            }

            return invalid.Count == 0;
        }

        if (!WillValidate || Validity.Valid)
        {
            return true;
        }

        DispatchTrustedEvent(new Event("invalid", new EventInit { Cancelable = true }));
        return false;
    }

    /// <summary>Checks the control as <see cref="CheckValidity"/> does; a host with a way to show the message to a user does so after this.</summary>
    /// <returns>true when it is valid or not validated</returns>
    public bool ReportValidity() => CheckValidity();

    internal ValidityFlags ValidityFlags()
    {
        var custom = _formState is { Custom.Length: > 0 };
        bool valueMissing = false, typeMismatch = false, patternMismatch = false, underflow = false, overflow = false, stepMismatch = false;

        if (Is("input"))
        {
            var type = InputType;
            var value = Value;
            if (HasAttribute("required"))
            {
                valueMissing = type switch
                {
                    "checkbox" => !Checked,
                    "radio" => !Checked && !RadioGroup().Any(each => each.Checked),
                    "file" => true,
                    _ => FormValues.IsValueMode(type) && Mutable && value.Length == 0,
                };
            }

            if (type == "email" && value.Length != 0)
            {
                var parts = HasAttribute("multiple") ? value.Split(',').Select(TrimSpace) : [value];
                typeMismatch = parts.Any(each => !EmailAddress.IsMatch(each));
            }
            else if (type == "url" && value.Length != 0)
            {
                typeMismatch = !Uri.TryCreate(value, UriKind.Absolute, out _);
            }

            if (FormValues.IsTextLike(type) && value.Length != 0 && GetAttribute("pattern") is { } pattern)
            {
                try
                {
                    var regex = new Regex("^(?:" + pattern + ")$", RegexOptions.CultureInvariant);
                    var each = type == "email" && HasAttribute("multiple") ? value.Split(',').Select(part => part.Trim()) : [value];
                    patternMismatch = each.Any(part => !regex.IsMatch(part));
                }
                catch (ArgumentException)
                {
                    // A pattern that is not a regular expression is ignored.
                }
            }

            if (HasNumberOrTime(type) && value.Length != 0 && FormValues.ToNumber(type, value) is { } number)
            {
                var low = FormValues.ToNumber(type, GetAttribute("min") ?? string.Empty);
                var high = FormValues.ToNumber(type, GetAttribute("max") ?? string.Empty);
                if (type == "time" && low is not null && high is not null && high < low)
                {
                    if (number < low && number > high)
                    {
                        underflow = overflow = true;
                    }
                }
                else
                {
                    underflow = low is not null && number < low;
                    overflow = high is not null && number > high;
                }

                if (StepInfo(type) is { } step)
                {
                    var quotient = (number - step.Base) / step.Scaled;
                    stepMismatch = Math.Abs(quotient - Math.Round(quotient)) > 1e-9 * Math.Max(1, Math.Abs(quotient));
                }
            }
        }
        else if (Is("textarea"))
        {
            valueMissing = HasAttribute("required") && Mutable && Value.Length == 0;
        }
        else if (Is("select") && HasAttribute("required"))
        {
            var chosen = SelectedOptions;
            var options = Options;
            var placeholder = !Multiple && DisplaySize == 1 && options.Count > 0 && options[0].Value.Length == 0 && ReferenceEquals(options[0].ParentNode, this);
            valueMissing = chosen.Count == 0 || chosen.All(each => each.Value.Length == 0 && placeholder && ReferenceEquals(each, options[0]));
        }

        // tooLong and tooShort apply to a value a user edited, and an edit is not something the DOM sees.
        return new ValidityFlags(valueMissing, typeMismatch, patternMismatch, false, false, underflow, overflow, stepMismatch, custom);
    }

    private static bool HasNumberOrTime(string type) => type is "date" or "month" or "week" or "time" or "datetime-local" or "number" or "range";

    // ----------------------------------------------------------------- stepUp and stepDown

    /// <summary>Raises the value of a number, range or date and time input by <paramref name="count"/> steps (the standard's <c>stepUp</c>).</summary>
    /// <param name="count">the number of steps</param>
    /// <exception cref="DomException">the input's type has no step, or <c>step="any"</c> (<see cref="DomException.InvalidStateError"/>)</exception>
    public void StepUp(int count = 1) => StepBy(count, 1);

    /// <summary>Lowers the value by <paramref name="count"/> steps (the standard's <c>stepDown</c>).</summary>
    /// <param name="count">the number of steps</param>
    /// <exception cref="DomException">the input's type has no step, or <c>step="any"</c> (<see cref="DomException.InvalidStateError"/>)</exception>
    public void StepDown(int count = 1) => StepBy(count, -1);

    private void StepBy(int count, int direction)
    {
        var type = Is("input") ? InputType : string.Empty;
        if (!HasNumberOrTime(type))
        {
            throw new DomException(DomException.InvalidStateError, "This form element is not steppable.");
        }

        if (StepInfo(type) is not { } info)
        {
            throw new DomException(DomException.InvalidStateError, "This form element does not have a step.");
        }

        var value = FormValues.ToNumber(type, Value) ?? 0;
        var min = FormValues.ToNumber(type, GetAttribute("min") ?? string.Empty);
        var max = FormValues.ToNumber(type, GetAttribute("max") ?? string.Empty);
        if (min is not null && max is not null && min > max)
        {
            return;
        }

        var next = value + info.Scaled * count * direction;
        if ((value - info.Base) % info.Scaled != 0)
        {
            next = direction > 0
                ? Math.Ceiling((value - info.Base) / info.Scaled) * info.Scaled + info.Base + info.Scaled * (count - 1)
                : Math.Floor((value - info.Base) / info.Scaled) * info.Scaled + info.Base - info.Scaled * (count - 1);
        }

        if (min is not null && next < min)
        {
            next = min.Value + ((info.Base - min.Value) % info.Scaled + info.Scaled) % info.Scaled;
        }

        if (max is not null && next > max)
        {
            next = max.Value - (((max.Value - info.Base) % info.Scaled) + info.Scaled) % info.Scaled;
        }

        if ((min is not null && next < min) || (max is not null && next > max) || (direction > 0 && value > next && count > 0 && max is not null))
        {
            return;
        }

        Value = FormValues.FromNumber(type, double.Parse(next.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
    }
}
