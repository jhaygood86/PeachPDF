#nullable disable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// ReSharper disable UnusedMember.Global

namespace PeachBrackets.Css
{
    internal sealed partial class StyleDeclaration : StylesheetNode, IProperties
    {
        private readonly Rule _parent;
        private readonly StylesheetParser _parser;
        public event Action<string> Changed;

        private StyleDeclaration(Rule parent, StylesheetParser parser)
        {
            _parent = parent;
            _parser = parser;
        }

        internal StyleDeclaration(StylesheetParser parser) : this(null, parser)
        {
        }

        internal StyleDeclaration() : this(null, null)
        {
        }

        internal StyleDeclaration(Rule parent) : this(parent, parent.Parser)
        {
        }

        public void Update(string value)
        {
            Clear();

            if (!string.IsNullOrEmpty(value)) _parser.AppendDeclarations(this, value);
        }

        public override void ToCss(TextWriter writer, IStyleFormatter formatter)
        {
            var list = new List<string>();
            var serialized = new List<string>();
            foreach (var declaration in Declarations)
            {
                var property = declaration.Name;
                if (IsStrictMode)
                {
                    if (serialized.Contains(property)) continue;

                    var shorthands = PropertyFactory.Instance.GetShorthands(property).ToList();
                    if (shorthands.Any())
                    {
                        var longhands = Declarations.Where(m => !serialized.Contains(m.Name)).ToList();
                        foreach (var shorthand in shorthands.OrderByDescending(m =>
                            PropertyFactory.Instance.GetLonghands(m).Length))
                        {
                            var rule = PropertyFactory.Instance.CreateShorthand(shorthand);
                            var properties = PropertyFactory.Instance.GetLonghands(shorthand);
                            var currentLonghands = longhands.Where(m => properties.Contains(m.Name)).ToArray();

                            if (currentLonghands.Length == 0) continue;

                            var important = currentLonghands.Count(m => m.IsImportant);

                            if (important > 0 && important != currentLonghands.Length) continue;

                            if (properties.Length != currentLonghands.Length) continue;

                            var value = rule.Stringify(currentLonghands);

                            if (string.IsNullOrEmpty(value)) continue;

                            list.Add(CompressedStyleFormatter.Instance.Declaration(shorthand, value, important != 0));

                            foreach (var longhand in currentLonghands)
                            {
                                serialized.Add(longhand.Name);
                                longhands.Remove(longhand);
                            }
                        }
                    }

                    if (serialized.Contains(property)) continue;
                    serialized.Add(property);
                }

                list.Add(declaration.ToCss(formatter));
            }

            writer.Write(formatter.Declarations(list));
        }

        public string RemoveProperty(string propertyName)
        {
            var value = GetPropertyValue(propertyName);
            RemovePropertyByName(propertyName);
            RaiseChanged();

            return value;
        }

        private void RemovePropertyByName(string propertyName)
        {
            propertyName = CanonicalLonghandName(propertyName);
            foreach (var declaration in Declarations)
            {
                if (!declaration.Name.Is(propertyName)) continue;
                RemoveChild(declaration);
                break;
            }

            if (!IsStrictMode || !PropertyFactory.Instance.IsShorthand(propertyName)) return;

            var longhands = PropertyFactory.Instance.GetLonghands(propertyName);
            foreach (var longhand in longhands) RemovePropertyByName(longhand);
        }

        public string GetPropertyPriority(string propertyName)
        {
            var property = GetProperty(propertyName);
            if (property is { IsImportant: true }) return Keywords.Important;
            if (!IsStrictMode || !PropertyFactory.Instance.IsShorthand(propertyName)) return string.Empty;

            var longhands = PropertyFactory.Instance.GetLonghands(propertyName);

            return longhands.Any(longhand => !GetPropertyPriority(longhand)
                .Isi(Keywords.Important))
                ? string.Empty
                : Keywords.Important;
        }

        public string GetPropertyValue(string propertyName)
        {
            var property = GetProperty(propertyName);
            if (property != null) return property.Value;

            if (!IsStrictMode || !PropertyFactory.Instance.IsShorthand(propertyName)) return string.Empty;

            var shortHand = PropertyFactory.Instance.CreateShorthand(propertyName);
            var declarations = PropertyFactory.Instance.GetLonghands(propertyName);
            var properties = new List<Property>();

            foreach (var declaration in declarations)
            {
                property = GetProperty(declaration);
                if (property == null) return string.Empty;
                properties.Add(property);
            }

            return shortHand.Stringify([.. properties]);
        }

        public void SetPropertyValue(string propertyName, string propertyValue)
        {
            SetProperty(propertyName, propertyValue);
        }

        public void SetPropertyPriority(string propertyName, string priority)
        {
            if (!string.IsNullOrEmpty(priority) && !priority.Isi(Keywords.Important)) return;

            var important = !string.IsNullOrEmpty(priority);
            var mappings = IsStrictMode && PropertyFactory.Instance.IsShorthand(propertyName)
                ? PropertyFactory.Instance.GetLonghands(propertyName)
                : Enumerable.Repeat(propertyName, 1);

            foreach (var mapping in mappings)
            {
                var property = GetProperty(mapping);
                if (property != null) property.IsImportant = important;
            }
        }

        public void SetProperty(string propertyName, string propertyValue, string priority = null)
        {
            if (!string.IsNullOrEmpty(propertyValue))
            {
                if (priority != null && !priority.Isi(Keywords.Important)) return;

                var value = _parser.ParseValue(propertyValue);
                if (value == null) return;

                var property = CreateProperty(propertyName);
                if (property == null || !property.TrySetValue(value)) return;

                property.IsImportant = priority != null;
                SetProperty(property);
                RaiseChanged();
            }
            else
            {
                RemoveProperty(propertyName);
            }
        }

        internal Property CreateProperty(string propertyName)
        {
            var property = GetProperty(propertyName);
            if (property != null) return property;

            property = PropertyFactory.Instance.Create(propertyName);
            if (property != null || IsStrictMode) return property;

            return new UnknownProperty(propertyName);
        }

        internal Property GetProperty(string name)
        {
            name = CanonicalLonghandName(name);
            return Declarations.FirstOrDefault(m => m.Name.Isi(name));
        }

        /// <summary>
        /// Resolves legacy property-name aliases to the canonical longhand name stored in
        /// <see cref="Declarations"/>. A <c>word-wrap</c> or <c>-webkit-box-shadow</c> declaration is constructed
        /// as its standard property, whose own name is necessarily the standard one; CSSOM reads, priority changes,
        /// and removals through either spelling must therefore address that same slot.
        /// </summary>
        private static string CanonicalLonghandName(string name) => VendorPropertyAliases.Canonicalize(name);

        internal void SetProperty(Property property)
        {
            if (property is ShorthandProperty shorthand)
            {
                SetShorthand(shorthand);
            }
            else
            {
                SetLonghand(property);
            }
        }

        internal void SetDeclarations(IEnumerable<Property> declarations)
        {
            ChangeDeclarations(declarations, _ => false, (o, n) => !o.IsImportant || n.IsImportant);
        }

        internal void UpdateDeclarations(IEnumerable<Property> declarations)
        {
            ChangeDeclarations(declarations, m => !m.CanBeInherited, (o, _) => o.IsInherited);
        }

        private void ChangeDeclarations(IEnumerable<Property> declarations, Predicate<Property> defaultSkip,
            Func<Property, Property, bool> removeExisting)
        {
            var propertyList = new List<Property>();
            foreach (var newDeclaration in declarations)
            {
                var skip = defaultSkip(newDeclaration);
                foreach (var oldDeclaration in Declarations)
                {
                    if (!oldDeclaration.Name.Is(newDeclaration.Name)) continue;

                    if (removeExisting(oldDeclaration, newDeclaration))
                        RemoveChild(oldDeclaration);
                    else
                        skip = true;
                    break;
                }

                if (!skip) propertyList.Add(newDeclaration);
            }

            foreach (var declaration in propertyList) AppendChild(declaration);
        }

        private void SetLonghand(Property property)
        {
            if (!_parser.Options.PreserveDuplicateProperties)
            {
                foreach (var declaration in Declarations)
                {
                    if (!declaration.Name.Is(property.Name)) continue;
                    RemoveChild(declaration);
                    break;
                }
            }

            AppendChild(property);
        }

        private void SetShorthand(ShorthandProperty shorthand)
        {
            if (SubstitutionFunctions.InTokens(shorthand.DeclaredValue.Original))
            {
                // A var() reference can't be split into per-longhand slices here — the referenced custom
                // property's value is only known per-element, at cascade time. Keep the shorthand
                // declaration whole so cascade-time substitution + shorthand expansion can handle it once resolved.
                SetLonghand(shorthand);
                return;
            }

            var properties = PropertyFactory.Instance.CreateLonghandsFor(shorthand.Name);
            shorthand.Export(properties);

            foreach (var property in properties) SetLonghand(property);
        }

        private void RaiseChanged()
        {
            Changed?.Invoke(CssText);
        }

        /// <summary>
        /// The declarations, as a struct enumerator: <c>foreach</c> over a style declaration runs per box per matched rule in the
        /// cascade, and the <see cref="IEnumerable{T}"/> route allocated an <c>OfType</c> iterator and boxed its enumerator each time.
        /// </summary>
        public DeclarationEnumerator GetEnumerator() => new(ChildList);

        IEnumerator<IProperty> IEnumerable<IProperty>.GetEnumerator()
        {
            return Declarations.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return Declarations.GetEnumerator();
        }

        internal struct DeclarationEnumerator
        {
            private readonly IReadOnlyList<IStylesheetNode> _children;
            private int _index;

            internal DeclarationEnumerator(IReadOnlyList<IStylesheetNode> children)
            {
                _children = children;
                _index = -1;
                Current = null!;
            }

            public Property Current { get; private set; }

            public bool MoveNext()
            {
                while (++_index < _children.Count)
                {
                    if (_children[_index] is Property property)
                    {
                        Current = property;
                        return true;
                    }
                }

                return false;
            }
        }

        public IRule Parent => _parent;
        public string this[int index] => Declarations.GetItemByIndex(index).Name;
        public string this[string name] => GetPropertyValue(name);
        public int Length => Declarations.Count();

        public bool IsStrictMode => /* IsReadOnly ||*/ _parser.Options.IncludeUnknownDeclarations == false;

        public IEnumerable<Property> Declarations => Children.OfType<Property>();

        public string CssText
        {
            get => this.ToCss();
            set
            {
                Update(value);
                RaiseChanged();
            }
        }

        public new string Clear
        {
            get => GetPropertyValue(PropertyNames.Clear);
            set => SetPropertyValue(PropertyNames.Clear, value);
        }

        /// <summary>The <c>-peachpdf-pdf-page-label</c> this rule set (or Prince's <c>-prince-pdf-page-label</c> spelling of it), or an empty string.</summary>
        public string PdfPageLabel
        {
            get
            {
                var own = GetPropertyValue(PropertyNames.PdfPageLabel);
                return string.IsNullOrEmpty(own) ? GetPropertyValue(PropertyNames.PrincePdfPageLabel) : own;
            }
            set => SetPropertyValue(PropertyNames.PdfPageLabel, value);
        }

        /// <summary>The <c>page</c> property (named for what it is: the name of the page a box goes on).</summary>
        public string PageName
        {
            get => GetPropertyValue(PropertyNames.PageName);
            set => SetPropertyValue(PropertyNames.PageName, value);
        }
    }
}
