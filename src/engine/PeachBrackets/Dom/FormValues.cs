using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PeachBrackets.Dom;

/// <summary>
/// The HTML standard's common microsyntaxes and the value sanitization of each <c>input</c> type: reading and writing the numbers, dates, times, months and weeks a form control holds,
/// and what each type makes of a value it is given. Times are in milliseconds since 1970 (UTC), as the standard's "valueAsNumber" has them; a month is a count of months since January 1970.
/// </summary>
public static class FormValues
{
    private static readonly string[] InputTypes =
        ["hidden", "text", "search", "tel", "url", "email", "password", "date", "month", "week", "time", "datetime-local", "number", "range", "color", "checkbox", "radio", "file", "submit", "image", "reset", "button"];

    private const double DayMs = 86400000;
    private const double WeekMs = 604800000;

    private static readonly Regex FloatText = new(@"^-?(?:[0-9]+|[0-9]*\.[0-9]+)(?:[eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant);
    private static readonly Regex DateText = new(@"^([0-9]{4,})-([0-9]{2})-([0-9]{2})$", RegexOptions.CultureInvariant);
    private static readonly Regex TimeText = new(@"^([0-9]{2}):([0-9]{2})(?::([0-9]{2})(?:\.([0-9]{1,3}))?)?$", RegexOptions.CultureInvariant);
    private static readonly Regex MonthText = new(@"^([0-9]{4,})-([0-9]{2})$", RegexOptions.CultureInvariant);
    private static readonly Regex WeekText = new(@"^([0-9]{4,})-W([0-9]{2})$", RegexOptions.CultureInvariant);
    private static readonly Regex LocalText = new(@"^(.+)[T ](.+)$", RegexOptions.CultureInvariant);
    private static readonly Regex ColorText = new(@"^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

    /// <summary>The type an <c>input</c> has for the value of its <c>type</c> attribute: the value in lower case when it names a type, else <c>text</c>.</summary>
    /// <param name="typeAttribute">the attribute's value, or null</param>
    /// <returns>the type</returns>
    public static string InputTypeOf(string? typeAttribute)
    {
        var type = (typeAttribute ?? string.Empty).ToLowerInvariant();
        return Array.IndexOf(InputTypes, type) >= 0 ? type : "text";
    }

    /// <summary>Whether the type holds a value the user edits as text or a number: every type but the buttons, <c>checkbox</c>, <c>radio</c>, <c>file</c>, <c>hidden</c> and <c>image</c> (the standard's "value" mode).</summary>
    /// <param name="type">the input type</param>
    public static bool IsValueMode(string type) => type is not ("hidden" or "checkbox" or "radio" or "file" or "submit" or "image" or "reset" or "button");

    /// <summary>Whether the type is one of the text fields: <c>text</c>, <c>search</c>, <c>tel</c>, <c>url</c>, <c>email</c> or <c>password</c>.</summary>
    /// <param name="type">the input type</param>
    public static bool IsTextLike(string type) => type is "text" or "search" or "tel" or "url" or "email" or "password";

    /// <summary>Reads a floating-point number by the standard's rules (no white space, no plus sign, finite), or null.</summary>
    /// <param name="text">the text</param>
    public static double? ParseFloat(string text) =>
        FloatText.IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    private static bool IsLeap(long year) => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

    private static int DaysIn(long year, int month) => month == 2 ? (IsLeap(year) ? 29 : 28) : month is 4 or 6 or 9 or 11 ? 30 : 31;

    // Days since 1970-01-01 of a date in the proleptic Gregorian calendar (Howard Hinnant's algorithm), and back.
    private static long DaysFromCivil(long year, int month, int day)
    {
        year -= month <= 2 ? 1 : 0;
        var era = (year >= 0 ? year : year - 399) / 400;
        var yearOfEra = year - era * 400;
        var dayOfYear = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1;
        var dayOfEra = yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear;
        return era * 146097 + dayOfEra - 719468;
    }

    private static (long Year, int Month, int Day) CivilFromDays(long days)
    {
        days += 719468;
        var era = (days >= 0 ? days : days - 146096) / 146097;
        var dayOfEra = days - era * 146097;
        var yearOfEra = (dayOfEra - dayOfEra / 1460 + dayOfEra / 36524 - dayOfEra / 146096) / 365;
        var year = yearOfEra + era * 400;
        var dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100);
        var monthIndex = (5 * dayOfYear + 2) / 153;
        var day = (int)(dayOfYear - (153 * monthIndex + 2) / 5 + 1);
        var month = (int)(monthIndex < 10 ? monthIndex + 3 : monthIndex - 9);
        return (year + (month <= 2 ? 1 : 0), month, day);
    }

    private static string Pad(long number, int width) => number.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

    private static bool TryDate(string text, out long year, out int month, out int day)
    {
        year = 0;
        month = 0;
        day = 0;
        var m = DateText.Match(text);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out year))
        {
            return false;
        }

        month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        day = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return year >= 1 && month is >= 1 and <= 12 && day >= 1 && day <= DaysIn(year, month);
    }

    private static bool TryTime(string text, out int hour, out int minute, out int second, out int milli)
    {
        hour = minute = second = milli = 0;
        var m = TimeText.Match(text);
        if (!m.Success)
        {
            return false;
        }

        hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        minute = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        second = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
        milli = m.Groups[4].Success ? int.Parse((m.Groups[4].Value + "00")[..3], CultureInfo.InvariantCulture) : 0;
        return hour <= 23 && minute <= 59 && second <= 59;
    }

    private static bool TryMonth(string text, out long year, out int month)
    {
        year = 0;
        month = 0;
        var m = MonthText.Match(text);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out year))
        {
            return false;
        }

        month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return year >= 1 && month is >= 1 and <= 12;
    }

    private static int WeeksInYear(long year)
    {
        // The weekday of January 1st: 0 is Sunday.
        var weekday = (int)(((DaysFromCivil(year, 1, 1) + 4) % 7 + 7) % 7);
        return weekday == 4 || (weekday == 3 && IsLeap(year)) ? 53 : 52;
    }

    private static bool TryWeek(string text, out long year, out int week)
    {
        year = 0;
        week = 0;
        var m = WeekText.Match(text);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out year))
        {
            return false;
        }

        week = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return year >= 1 && week >= 1 && week <= WeeksInYear(year);
    }

    private static double WeekStart(long year, int week)
    {
        var jan4 = DaysFromCivil(year, 1, 4);
        var weekday = (int)((((jan4 + 4) % 7 + 7) % 7 + 6) % 7);
        return (jan4 - weekday) * DayMs + (week - 1) * WeekMs;
    }

    /// <summary>The number a value of an input type stands for, or null when it is not a valid value of that type: the number itself for <c>number</c> and <c>range</c>, milliseconds since 1970 for the dates and times, months since 1970 for <c>month</c>.</summary>
    /// <param name="type">the input type</param>
    /// <param name="text">the value</param>
    public static double? ToNumber(string type, string text)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(text);
        switch (type)
        {
            case "number" or "range":
                return ParseFloat(text);
            case "date":
                return TryDate(text, out var y, out var mo, out var d) ? DaysFromCivil(y, mo, d) * DayMs : null;
            case "month":
                return TryMonth(text, out var my, out var mm) ? (my - 1970) * 12 + (mm - 1) : null;
            case "week":
                return TryWeek(text, out var wy, out var w) ? WeekStart(wy, w) : null;
            case "time":
                return TryTime(text, out var h, out var mi, out var s, out var ms) ? ((h * 60 + mi) * 60 + s) * 1000.0 + ms : null;
            case "datetime-local":
                var m = LocalText.Match(text);
                if (m.Success && TryDate(m.Groups[1].Value, out var ly, out var lm, out var ld) && TryTime(m.Groups[2].Value, out var lh, out var lmi, out var ls, out var lms))
                {
                    return DaysFromCivil(ly, lm, ld) * DayMs + ((lh * 60 + lmi) * 60 + ls) * 1000.0 + lms;
                }

                return null;
        }

        return null;
    }

    private static string TimeString(double milliseconds)
    {
        var hours = (long)Math.Floor(milliseconds / 3600000);
        var minutes = (long)Math.Floor(milliseconds / 60000) % 60;
        var seconds = (long)Math.Floor(milliseconds / 1000) % 60;
        var fraction = (long)(milliseconds % 1000);
        var text = Pad(hours, 2) + ":" + Pad(minutes, 2);
        if (seconds != 0 || fraction != 0)
        {
            text += ":" + Pad(seconds, 2);
            if (fraction != 0)
            {
                text += "." + Pad(fraction, 3).TrimEnd('0');
            }
        }

        return text;
    }

    /// <summary>The value of an input type that stands for a number (the inverse of <see cref="ToNumber"/>): the empty string when the number is not finite.</summary>
    /// <param name="type">the input type</param>
    /// <param name="number">the number</param>
    public static string FromNumber(string type, double number)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (!double.IsFinite(number))
        {
            return string.Empty;
        }

        switch (type)
        {
            case "number" or "range":
                return NumberToString(number);
            case "date":
            {
                var (year, month, day) = CivilFromDays((long)Math.Floor(number / DayMs));
                return Pad(year, 4) + "-" + Pad(month, 2) + "-" + Pad(day, 2);
            }

            case "month":
            {
                var year = (long)Math.Floor(number / 12) + 1970;
                var month = (int)(((number % 12) + 12) % 12) + 1;
                return Pad(year, 4) + "-" + Pad(month, 2);
            }

            case "week":
            {
                var thursday = CivilFromDays((long)Math.Floor((number + 3 * DayMs) / DayMs));
                var year = thursday.Year;
                var week = (long)Math.Floor((number - WeekStart(year, 1)) / WeekMs) + 1;
                if (week < 1)
                {
                    year--;
                    week = (long)Math.Floor((number - WeekStart(year, 1)) / WeekMs) + 1;
                }

                return Pad(year, 4) + "-W" + Pad(week, 2);
            }

            case "time":
                return TimeString(((number % DayMs) + DayMs) % DayMs);
            case "datetime-local":
                return FromNumber("date", number) + "T" + TimeString(((number % DayMs) + DayMs) % DayMs);
        }

        return string.Empty;
    }

    /// <summary>A number as a script writes it (<c>String(n)</c>): the shortest text that reads back as the same number, in exponent form from 1e21 and below 1e-6.</summary>
    /// <param name="number">the number</param>
    public static string NumberToString(double number)
    {
        if (number == 0)
        {
            return "0";
        }

        if (!double.IsFinite(number))
        {
            return double.IsNaN(number) ? "NaN" : number > 0 ? "Infinity" : "-Infinity";
        }

        var negative = number < 0;
        var shortest = Math.Abs(number).ToString("E16", CultureInfo.InvariantCulture);

        // The shortest round-trip digits: .NET's "R" text, split into digits and exponent whatever form it takes.
        var round = Math.Abs(number).ToString("R", CultureInfo.InvariantCulture);
        var exponent = 0;
        var mantissa = round;
        if (round.IndexOfAny(['E', 'e']) is var e and >= 0)
        {
            exponent = int.Parse(round[(e + 1)..], CultureInfo.InvariantCulture);
            mantissa = round[..e];
        }

        _ = shortest;
        var point = mantissa.IndexOf('.');
        var digits = mantissa.Replace(".", string.Empty, StringComparison.Ordinal);
        var pointPosition = (point < 0 ? mantissa.Length : point) + exponent;
        var leading = digits.Length - digits.TrimStart('0').Length;
        digits = digits.TrimStart('0');
        pointPosition -= leading;
        digits = digits.TrimEnd('0');
        if (digits.Length == 0)
        {
            return "0";
        }

        var k = digits.Length;
        var n = pointPosition;
        var builder = new StringBuilder();
        if (negative)
        {
            builder.Append('-');
        }

        if (k <= n && n <= 21)
        {
            builder.Append(digits).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            builder.Append(digits, 0, n).Append('.').Append(digits, n, k - n);
        }
        else if (-6 < n && n <= 0)
        {
            builder.Append("0.").Append('0', -n).Append(digits);
        }
        else
        {
            var exp = n - 1;
            builder.Append(digits[0]);
            if (k > 1)
            {
                builder.Append('.').Append(digits, 1, k - 1);
            }

            builder.Append('e').Append(exp < 0 ? '-' : '+').Append(Math.Abs(exp).ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string TrimAscii(string text) => text.Trim(' ', '\t', '\n', '\f', '\r');

    /// <summary>The standard's value sanitization algorithm of an input type: what a value becomes when the control takes it.</summary>
    /// <param name="type">the input type</param>
    /// <param name="value">the value</param>
    /// <returns>the sanitized value</returns>
    public static string Sanitize(string type, string value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        switch (type)
        {
            case "text" or "search" or "tel" or "password":
                return value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
            case "url" or "email":
                return TrimAscii(value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal));
            case "number" or "range":
                return ParseFloat(value) is null ? string.Empty : value;
            case "date" or "month" or "week" or "time":
                return ToNumber(type, value) is null ? string.Empty : value;
            case "datetime-local":
                return ToNumber(type, value) is null ? string.Empty : ReplaceFirst(value, ' ', 'T');
            case "color":
                return ColorText.IsMatch(value) ? value.ToLowerInvariant() : "#000000";
        }

        return value;
    }

    private static string ReplaceFirst(string value, char from, char to)
    {
        var at = value.IndexOf(from);
        return at < 0 ? value : string.Concat(value.AsSpan(0, at), to.ToString(), value.AsSpan(at + 1));
    }
}
