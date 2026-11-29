// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to an end,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
// 
// - Sun Tsu,
// "The Art of War"

using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Html.Dom
{
    internal sealed class HtmlTag
    {
        /// <summary>
        /// Init.
        /// </summary>
        /// <param name="name">the name of the html tag</param>
        /// <param name="isSingle">if the tag is single placed; in other words it doesn't have a separate closing tag;</param>
        /// <param name="attributes">collection of attributes and their value the html tag has</param>
        public HtmlTag(string name, bool isSingle, Dictionary<string, string>? attributes = null)
        {
            ArgChecker.AssertArgNotNullOrEmpty(name, "name");

            Name = name;
            IsSingle = isSingle;
            // The parser hands over a dictionary it built in the form kept here; copy only a caller's own.
            Attributes = attributes is null || ReferenceEquals(attributes.Comparer, StringComparer.OrdinalIgnoreCase)
                ? attributes
                : attributes.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets the name of this tag. Settable only internally - used by the declarative document-building
        /// API's <c>IContainer.Tag(string)</c> to rename a synthetic tag (e.g. the "div" a declaratively-built
        /// box is created with) after construction, so a document-level stylesheet's own type selector
        /// (<c>li { ... }</c>) can target it. Never reassigned for a box produced by HTML parsing.
        /// </summary>
        public string Name { get; internal set; }

        /// <summary>
        /// Gets collection of attributes and their value the html tag has
        /// </summary>
        public Dictionary<string, string>? Attributes { get; private set; }

        /// <summary>
        /// The element's position in the source, in document order, numbered once the document is parsed (-1 before that and for an element the
        /// parser did not read). It names the element across the re-parse that applies a change of <c>:hover</c>/<c>:focus</c> state.
        /// </summary>
        public int SourceOrdinal { get; internal set; } = -1;

        /// <summary>The element of the DOM this tag stands for, when the box tree was made from one (a box made by anything else has none).</summary>
        internal PeachBrackets.Dom.Element? Node { get; set; }

        /// <summary>
        /// Gets if the tag is single placed; in other words it doesn't have a separate closing tag; <br/>
        /// e.g. &lt;br&gt;
        /// </summary>
        public bool IsSingle { get; }

        /// <summary>
        /// is the html tag has attributes.
        /// </summary>
        /// <returns>true - has attributes, false - otherwise</returns>
        public bool HasAttributes()
        {
            return Attributes is not null && Attributes.Count > 0;
        }

        /// <summary>
        /// Gets a boolean indicating if the attribute list has the specified attribute
        /// </summary>
        /// <param name="attribute">attribute name to check if exists</param>
        /// <returns>true - attribute exists, false - otherwise</returns>
        public bool HasAttribute(string attribute)
        {
            return Attributes is not null && Attributes.ContainsKey(attribute);
        }

        /// <summary>
        /// Get attribute value for given attribute name or null if not exists.
        /// </summary>
        /// <param name="attribute">attribute name to get by</param>
        /// <param name="defaultValue">optional: value to return if attribute is not specified</param>
        /// <returns>attribute value or null if not found</returns>
        public string? TryGetAttribute(string attribute, string? defaultValue = null)
        {
            if (Attributes is not null && Attributes.TryGetValue(attribute, out var value))
            {
                return value;
            }

            return defaultValue;
        }

        /// <summary>
        /// Whether <paramref name="other"/> is the same element as far as a selector or the cascade can tell: the same name and
        /// exactly the same attributes, with the same values.
        /// </summary>
        internal bool HasSameSignature(HtmlTag other)
        {
            if (!string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase)) return false;

            var mine = Attributes;
            var theirs = other.Attributes;
            var count = mine?.Count ?? 0;
            if (count != (theirs?.Count ?? 0)) return false;
            if (count == 0) return true;

            foreach (var (name, value) in mine!)
            {
                if (!theirs!.TryGetValue(name, out var otherValue) || !string.Equals(value, otherValue, StringComparison.Ordinal)) return false;
            }

            return true;
        }

        /// <summary>
        /// Sets an attribute's resolved value, creating the attribute dictionary if this tag had none. Used
        /// by the <c>dir="auto"</c>/<c>&lt;bdi&gt;</c> directionality pre-pass to write back the resolved
        /// <c>ltr</c>/<c>rtl</c> result so it rides the normal UA-stylesheet attribute-selector rules.
        /// </summary>
        internal void SetAttribute(string name, string value)
        {
            Attributes ??= [with(StringComparer.OrdinalIgnoreCase)];
            Attributes[name] = value;
        }

        /// <summary>Removes an attribute, when this tag has it.</summary>
        internal void RemoveAttribute(string name) => Attributes?.Remove(name);

        public override string ToString()
        {
            if (Attributes is null)
            {
                return $"<{Name}>";
            }

            else
            {
                var sb = new StringBuilder();
                sb.Append('<').Append(Name);

                foreach (var attribute in Attributes)
                {
                    sb.Append(' ').Append(attribute.Key).Append("=\"").Append(attribute.Value).Append('"');
                }

                sb.Append('>');

                return sb.ToString();
            }
        }
    }
}