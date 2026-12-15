using PeachBrackets.Css;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Globalization;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// Represents and gets info about a CSS Length
    /// </summary>
    /// <remarks>
    /// http://www.w3.org/TR/CSS21/syndata.html#length-units
    /// </remarks>
    internal sealed class CssLength
    {
        #region Fields

        private readonly double _number;

        #endregion


        /// <summary>
        /// Creates a new CssLength from a length specified on a CSS style sheet or fragment
        /// </summary>
        /// <param name="length">Length as specified in the Style Sheet or style fragment</param>
        public CssLength(string length)
        {
            Length = length;
            _number = 0f;
            Unit = CssUnit.None;
            IsPercentage = false;

            //Return zero if no length specified, zero specified
            if (string.IsNullOrEmpty(length) || length == "0")
                return;

            //If percentage, use ParseNumber
            if (length.EndsWith('%'))
            {
                _number = CssValueParser.ParseNumber(length, 1);
                IsPercentage = true;
                return;
            }

            //If no units, has error
            if (length.Length < 3)
            {
                _ = double.TryParse(length, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _number);
                HasError = true;
                return;
            }

            //Get units of the length; "rem" is the one three-letter unit, and its last two letters read as "em"
            var isRem = length.EndsWith(UnitNames.Rem, StringComparison.Ordinal);
            ReadOnlySpan<char> u = isRem ? UnitNames.Rem : length.AsSpan(length.Length - 2, 2);

            //Number of the length
            var number = isRem ? length.AsSpan()[..^3] : length.AsSpan()[..^2];

            //TODO: Units behave different in paper and in screen!
            switch (u)
            {
                case UnitNames.Em:
                    Unit = CssUnit.Ems;
                    IsRelative = true;
                    break;
                case UnitNames.Ex:
                    Unit = CssUnit.Ex;
                    IsRelative = true;
                    break;
                case UnitNames.Px:
                    Unit = CssUnit.Pixels;
                    IsRelative = true;
                    break;
                case UnitNames.Mm:
                    Unit = CssUnit.Milimeters;
                    break;
                case UnitNames.Cm:
                    Unit = CssUnit.Centimeters;
                    break;
                case UnitNames.In:
                    Unit = CssUnit.Inches;
                    break;
                case UnitNames.Pt:
                    Unit = CssUnit.Points;
                    break;
                case UnitNames.Pc:
                    Unit = CssUnit.Picas;
                    break;
                case UnitNames.Rem:
                    Unit = CssUnit.Rem;
                    IsRelative = true;
                    break;
                default:
                    HasError = true;
                    return;
            }

            if (!double.TryParse(number, NumberStyles.Number, NumberFormatInfo.InvariantInfo, out _number))
            {
                HasError = true;
            }
        }


        #region Props

        /// <summary>
        /// Gets the number in the length
        /// </summary>
        public double Number => _number;

        /// <summary>
        /// Gets if the length has some parsing error
        /// </summary>
        public bool HasError { get; }


        /// <summary>
        /// Gets if the length represents a precentage (not actually a length)
        /// </summary>
        public bool IsPercentage { get; }


        /// <summary>
        /// Gets if the length is specified in relative units
        /// </summary>
        public bool IsRelative { get; }

        /// <summary>
        /// Gets the unit of the length
        /// </summary>
        public CssUnit Unit { get; }

        /// <summary>
        /// Gets the length as specified in the string
        /// </summary>
        public string Length { get; }

        #endregion


        #region Methods

        /// <summary>
        /// If length is in Ems, returns its value in points
        /// </summary>
        /// <param name="emSize">Em size factor to multiply</param>
        /// <returns>Points size of this em</returns>
        /// <exception cref="InvalidOperationException">If length has an error or isn't in ems</exception>
        public CssLength ConvertEmToPoints(double emSize)
        {
            if (HasError)
                throw new InvalidOperationException("Invalid length");
            if (Unit != CssUnit.Ems)
                throw new InvalidOperationException("Length is not in ems");

            // Fixed-point at full double precision: "0.0" rounded 1.25pt to 1.3pt, an error letter-spacing
            // then repeats on every character (issue #2569). Not "R", whose exponent form ("1E-05") the
            // constructor's NumberStyles.Number parse and the CSS value parsers both reject.
            return new CssLength(
                $"{(Number * emSize).ToString("0.###############", NumberFormatInfo.InvariantInfo)}pt");
        }


        /// <summary>
        /// Returns the length formatted ready for CSS interpreting.
        /// </summary>
        /// <returns></returns>
        public override string ToString()
        {
            if (HasError)
            {
                return string.Empty;
            }

            if (IsPercentage)
            {
                return string.Format(NumberFormatInfo.InvariantInfo, "{0}%", Number);
            }

            var u = string.Empty;

            switch (Unit)
            {
                case CssUnit.None:
                    break;
                case CssUnit.Ems:
                    u = "em";
                    break;
                case CssUnit.Pixels:
                    u = "px";
                    break;
                case CssUnit.Ex:
                    u = "ex";
                    break;
                case CssUnit.Inches:
                    u = "in";
                    break;
                case CssUnit.Centimeters:
                    u = "cm";
                    break;
                case CssUnit.Milimeters:
                    u = "mm";
                    break;
                case CssUnit.Points:
                    u = "pt";
                    break;
                case CssUnit.Picas:
                    u = "pc";
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            // Fixed-point, as in ConvertEmToPoints: the default form writes a tiny value as "1.2E-06", which
            // this type and the CSS value parsers cannot read back.
            return Number.ToString("0.###############", NumberFormatInfo.InvariantInfo) + u;
        }

        #endregion
    }
}