#nullable disable

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Css
{
    internal sealed class SelectorConstructor
    {
        private readonly Stack<Combinator> _combinators;
        private State _state;
        private ISelector _temp;
        private ListSelector _group;
        private ComplexSelector _complex;
        private Combinator _pendingLeadingCombinator = Combinator.Descendent;
        private List<Combinator> _leadingCombinators;
        private string _attrName;
        private string _attrValue;
        private string _attrOp;
        private string _attrNs;
        private AttrCaseSensitivity _attrCase;
        private bool _valid;
        private bool _ready;
        private AttributeSelectorFactory _attributeSelector;
        private PseudoElementSelectorFactory _pseudoElementSelector;
        private PseudoClassSelectorFactory _pseudoClassSelector;

        public SelectorConstructor(AttributeSelectorFactory attributeSelector,
            PseudoClassSelectorFactory pseudoClassSelector, PseudoElementSelectorFactory pseudoElementSelector)
        {
            _combinators = new Stack<Combinator>();
            Reset(attributeSelector, pseudoClassSelector, pseudoElementSelector);
        }

        private enum State : byte
        {
            Data,
            Attribute,
            AttributeOperator,
            AttributeValue,
            AttributeEnd,
            Class,
            PseudoClass,
            PseudoElement
        }

        private static readonly FrozenDictionary<string, Func<SelectorConstructor, FunctionState>> PseudoClassFunctions =
            new Dictionary<string, Func<SelectorConstructor, FunctionState>>(StringComparer.OrdinalIgnoreCase)
            {
                {PseudoClassNames.NthChild, ctx => new ChildFunctionState<FirstChildSelector>(ctx)},
                {PseudoClassNames.NthLastChild, ctx => new ChildFunctionState<LastChildSelector>(ctx)},
                {PseudoClassNames.NthOfType, ctx => new ChildFunctionState<FirstTypeSelector>(ctx, false)},
                {PseudoClassNames.NthLastOfType, ctx => new ChildFunctionState<LastTypeSelector>(ctx, false)},
                {PseudoClassNames.NthColumn, ctx => new ChildFunctionState<FirstColumnSelector>(ctx, false)},
                {PseudoClassNames.NthLastColumn, ctx => new ChildFunctionState<LastColumnSelector>(ctx, false)},
                {PseudoClassNames.Not, ctx => new NotFunctionState(ctx)},
                {PseudoClassNames.Dir, _ => new DirFunctionState()},
                {PseudoClassNames.Lang, _ => new LangFunctionState()},
                {PseudoClassNames.Contains, _ => new ContainsFunctionState()},
                {PseudoClassNames.Has, ctx => new HasFunctionState(ctx)},
                {PseudoClassNames.Matches, ctx => new MatchesFunctionState(ctx, PseudoClassNames.Matches)},
                {PseudoClassNames.Is, ctx => new MatchesFunctionState(ctx, PseudoClassNames.Is)},
                {PseudoClassNames.Where, ctx => new MatchesFunctionState(ctx, PseudoClassNames.Where)},
                {PseudoClassNames.HostContext, ctx => new HostContextFunctionState(ctx)},
                {PseudoClassNames.Host, ctx => new HostFunctionState(ctx)},
                // `:-webkit-any()`/`:-moz-any()` are the legacy vendor spellings of `:is()` and behave
                // identically, so they get the real matcher rather than the never-matching vendor path
                // UnmatchableSelectors would otherwise route them down.
                {PseudoClassNames.WebkitAny, ctx => new MatchesFunctionState(ctx, PseudoClassNames.WebkitAny)},
                {PseudoClassNames.MozAny, ctx => new MatchesFunctionState(ctx, PseudoClassNames.MozAny)}
            }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        // The pseudo-elements that take an argument and have a matcher of their own (CSS Shadow Parts, CSS Scoping 1).
        private static readonly FrozenDictionary<string, Func<SelectorConstructor, FunctionState>> PseudoElementFunctions =
            new Dictionary<string, Func<SelectorConstructor, FunctionState>>(StringComparer.OrdinalIgnoreCase)
            {
                {PseudoElementNames.Slotted, ctx => new SlottedFunctionState(ctx)},
                {PseudoElementNames.Part, _ => new PartFunctionState()},
            }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        public bool IsValid => _valid && _ready;
        public bool IsNested { get; private set; }

        /// <summary>
        /// Whether the list is a forgiving selector list (Selectors 4, "forgiving-selector-list": the arguments of <c>:is()</c> and <c>:where()</c>): an alternative that
        /// does not parse is dropped and the others stay, instead of the whole list being invalid.
        /// </summary>
        public bool Forgiving { get; set; }

        // How many alternatives of a forgiving list were kept.
        private int _kept;

        internal int KeptAlternatives => _kept;

        /// <summary>Judges the alternative being read when a forgiving list ends: it is dropped when it is invalid or unfinished.</summary>
        public void FinishForgiving()
        {
            if (!Forgiving)
                return;

            if (!_valid || !_ready || _state != State.Data)
                DropAlternative();
            else if (_temp != null || _complex != null)
                _kept++;
        }

        // Forgets the alternative being read, whatever state it was left in.
        private void DropAlternative()
        {
            _state = State.Data;
            _combinators.Clear();
            _temp = null;
            _complex = null;
            _pendingLeadingCombinator = Combinator.Descendent;
            _valid = true;
            _ready = true;
        }

        public ISelector GetResult()
        {
            if (!IsValid)
            {
                var selector = new UnknownSelector();
                return selector;
            }

            if (_complex != null)
            {
                _complex.ConcludeSelector(_temp);
                _temp = _complex;
                _complex = null;
            }

            if (_group == null || _group.Length == 0) return _temp ?? AllSelector.Create();

            if (_temp == null && _group.Length == 1) return _group[0];

            if (_temp != null)
            {
                _group.Add(_temp);
                _temp = null;
            }

            return _group;
        }

        /// <summary>
        /// Like <see cref="GetResult"/>, but wraps each (possibly comma-separated) alternative with the
        /// leading combinator captured for it, for :has()'s forgiving-relative-selector-list grammar
        /// (CSS Selectors 4 §4.5) - only HasFunctionState calls this. An alternative whose leading
        /// combinator is anything other than child/adjacent-sibling/sibling (the default descendant
        /// case, and any other combinator that can reach this position, e.g. a namespace pipe) is
        /// returned unwrapped, reproducing the pre-existing behavior for those cases exactly.
        /// </summary>
        public ISelector GetRelativeResult()
        {
            if (!IsValid) return new UnknownSelector();

            if (_complex != null)
            {
                _complex.ConcludeSelector(_temp);
                _temp = _complex;
                _complex = null;
            }

            var alternativeCount = (_group?.Length ?? 0) + (_temp != null ? 1 : 0);
            if (alternativeCount == 0) return AllSelector.Create();

            if (alternativeCount == 1)
            {
                return _temp != null
                    ? WrapRelative(_pendingLeadingCombinator, _temp)
                    : WrapRelative(_leadingCombinators[0], _group[0]);
            }

            var list = new ListSelector();
            if (_group != null)
            {
                for (var i = 0; i < _group.Length; i++)
                    list.Add(WrapRelative(_leadingCombinators[i], _group[i]));
            }
            if (_temp != null)
            {
                list.Add(WrapRelative(_pendingLeadingCombinator, _temp));
            }
            return list;
        }

        private static ISelector WrapRelative(Combinator combinator, ISelector selector) =>
            combinator == Combinator.Child || combinator == Combinator.AdjacentSibling ||
            combinator == Combinator.Sibling
                ? new RelativeSelector(combinator, selector)
                : selector;

        public void Apply(Token token)
        {
            if (token.Type == TokenType.Comment) return;

            switch (_state)
            {
                case State.Data:
                    OnData(token);
                    break;
                case State.Class:
                    OnClass(token);
                    break;
                case State.Attribute:
                    OnAttribute(token);
                    break;
                case State.AttributeOperator:
                    OnAttributeOperator(token);
                    break;
                case State.AttributeValue:
                    OnAttributeValue(token);
                    break;
                case State.AttributeEnd:
                    OnAttributeEnd(token);
                    break;
                case State.PseudoClass:
                    OnPseudoClass(token);
                    break;
                case State.PseudoElement:
                    OnPseudoElement(token);
                    break;
                default:
                    _valid = false;
                    break;
            }
        }

        public SelectorConstructor Reset(AttributeSelectorFactory attributeSelector,
            PseudoClassSelectorFactory pseudoClassSelector, PseudoElementSelectorFactory pseudoElementSelector)
        {
            _attrName = null;
            _attrValue = null;
            _attrNs = null;
            _attrCase = AttrCaseSensitivity.Default;
            _attrOp = string.Empty;
            _state = State.Data;
            _combinators.Clear();
            _temp = null;
            _group = null;
            _complex = null;
            _pendingLeadingCombinator = Combinator.Descendent;
            _leadingCombinators = null;
            _valid = true;
            IsNested = false;
            Forgiving = false;
            _kept = 0;
            _ready = true;
            _attributeSelector = attributeSelector;
            _pseudoClassSelector = pseudoClassSelector;
            _pseudoElementSelector = pseudoElementSelector;
            return this;
        }

        private void OnData(Token token)
        {
            switch (token.Type)
            {
                case TokenType.SquareBracketOpen:
                    _attrName = null;
                    _attrValue = null;
                    _attrOp = string.Empty;
                    _attrNs = null;
                    _attrCase = AttrCaseSensitivity.Default;
                    _state = State.Attribute;
                    _ready = false;
                    break;
                case TokenType.Colon:
                    _state = State.PseudoClass;
                    _ready = false;
                    break;
                case TokenType.Hash:
                    Insert(IdSelector.Create(token.Data.ToString()));
                    _ready = true;
                    break;
                case TokenType.Ident:
                    Insert(TypeSelector.Create(token.Data.ToString()));
                    _ready = true;
                    break;
                case TokenType.Whitespace:
                    Insert(Combinator.Descendent);
                    break;
                case TokenType.Delim:
                    OnDelim(token);
                    break;
                case TokenType.GreaterThan:
                    OnDelim(token);
                    break;
                case TokenType.Comma:
                    InsertOr();
                    _ready = false;
                    break;
                default:
                    _valid = false;
                    break;
            }
        }

        private void OnAttribute(Token token)
        {
            if (token.Type == TokenType.Whitespace) return;

            if (token.Type == TokenType.Ident || token.Type == TokenType.String)
            {
                _state = State.AttributeOperator;
                _attrName = token.Data.ToString();
            }
            else if (token.Type == TokenType.Delim && token.Data.Is(Combinators.Pipe))
            {
                _state = State.Attribute;
                _attrNs = string.Empty;
            }
            else if (token.Type == TokenType.Delim && token.Data.Is(Keywords.Asterisk))
            {
                _state = State.AttributeOperator;
                _attrName = token.ToValue();
            }
            else
            {
                _state = State.Data;
                _valid = false;
            }
        }

        private void OnAttributeOperator(Token token)
        {
            if (token.Type == TokenType.Whitespace) return;

            if (token.Type == TokenType.SquareBracketClose)
            {
                _state = State.AttributeValue;
                OnAttributeEnd(token);
            }
            else if (token.Type == TokenType.Match || token.Type == TokenType.Delim)
            {
                _state = State.AttributeValue;
                _attrOp = token.ToValue();

                if (_attrOp != Combinators.Pipe) return;
                _attrNs = _attrName;
                _attrName = null;
                _attrOp = string.Empty;
                _state = State.Attribute;
            }
            else
            {
                _state = State.AttributeEnd;
                _valid = false;
            }
        }

        private void OnAttributeValue(Token token)
        {
            if (token.Type == TokenType.Whitespace) return;

            if (token.Type == TokenType.Ident || token.Type == TokenType.String ||
                token.Type == TokenType.Number)
            {
                _state = State.AttributeEnd;
                _attrValue = token.Data.ToString();
            }
            else
            {
                _state = State.Data;
                _valid = false;
            }
        }

        private void OnAttributeEnd(Token token)
        {
            if (token.Type == TokenType.Whitespace) return;

            // Selectors 4 §6.3: `[attr=value i]` / `[attr=value s]` - the modifier is an identifier
            // (matched ASCII case-insensitively) that may follow the value, whitespace optional
            // (`[a="b"i]`), and is only meaningful with an operator and a value. Anything else in this
            // slot, or a second modifier, leaves the selector invalid.
            if (token.Type == TokenType.Ident && _attrValue != null && _attrCase == AttrCaseSensitivity.Default)
            {
                var flag = token.Data.ToString();

                if (flag.Equals("i", StringComparison.OrdinalIgnoreCase))
                {
                    _attrCase = AttrCaseSensitivity.Insensitive;
                    return;
                }

                if (flag.Equals("s", StringComparison.OrdinalIgnoreCase))
                {
                    _attrCase = AttrCaseSensitivity.Sensitive;
                    return;
                }
            }

            _state = State.Data;
            _ready = true;
            if (token.Type == TokenType.SquareBracketClose)
            {
                var selector = _attributeSelector.Create(_attrOp, _attrName, _attrValue, _attrNs, _attrCase);
                Insert(selector);
            }
            else
            {
                _valid = false;
            }
        }

        private void OnPseudoClass(Token token)
        {
            _state = State.Data;
            _ready = true;
            switch (token.Type)
            {
                case TokenType.Colon:
                    _state = State.PseudoElement;
                    return;
                case TokenType.Function:
                    {
                        var sel = GetPseudoFunction(token);
                        if (sel != null)
                        {
                            Insert(sel);
                            return;
                        }
                    }
                    break;
                case TokenType.Ident:
                    {
                        var sel = _pseudoClassSelector.Create(token.Data.ToString());
                        if (sel != null)
                        {
                            Insert(sel);
                            return;
                        }
                    }
                    break;
            }

            _valid = false;
        }

        // `::highlight( name )` and `::highlight(name)` are the same selector, and a highlight is looked up by its text: the name is trimmed
        // and the function keyword lowercased (the name itself is a case-sensitive custom ident).
        private static string NormalizeFunctionalPseudoElement(string value)
        {
            if (!value.StartsWith("highlight(", StringComparison.OrdinalIgnoreCase)) return value;

            var open = value.IndexOf('(');
            var close = value.LastIndexOf(')');
            return close > open ? $"highlight({value.Substring(open + 1, close - open - 1).Trim()})" : value;
        }

        private void OnPseudoElement(Token token)
        {
            _state = State.Data;
            _ready = true;

            var sel = token.Type switch
            {
                TokenType.Function when PseudoElementFunctions.ContainsKey(token.Data.ToString()) => GetPseudoElementFunction(token),
                TokenType.Ident => _pseudoElementSelector.Create(token.Data.ToString()),
                // A functional pseudo-element PeachPDF recognizes but can never match (`::part()`,
                // `::slotted()`, `::highlight()`, `::view-transition-*()`, any vendor extension). The
                // argument belongs to the selector's identity, so the whole "part(foo)" text becomes the
                // selector's name - which no branch of CssData's pseudo-element matcher answers, hence
                // it selects nothing. See UnmatchableSelectors.
                TokenType.Function when UnmatchableSelectors.IsFunctionalPseudoElement(token.Data.ToString()) =>
                    PseudoElementSelector.Create(NormalizeFunctionalPseudoElement(token.ToValue())),
                _ => null
            };

            if (sel != null)
            {
                _valid = _valid && !IsNested;
                Insert(sel);
                return;
            }

            _valid = false;
        }

        private void OnClass(Token token)
        {
            _state = State.Data;
            _ready = true;
            if (token.Type == TokenType.Ident)
                Insert(ClassSelector.Create(token.Data.ToString()));
            else
                _valid = false;
        }

        private void InsertOr()
        {
            if (Forgiving && (!_valid || _temp == null || _state != State.Data))
            {
                DropAlternative();
                return;
            }

            if (_temp == null) return;

            if (Forgiving)
                _kept++;

            _group ??= [];

            if (_complex != null)
            {
                _complex.ConcludeSelector(_temp);
                _group.Add(_complex);
                _complex = null;
            }
            else
            {
                _group.Add(_temp);
            }

            _leadingCombinators ??= [];
            _leadingCombinators.Add(_pendingLeadingCombinator);
            _pendingLeadingCombinator = Combinator.Descendent;

            _temp = null;
        }

        private void Insert(ISelector selector)
        {
            if (_temp != null)
            {
                if (_combinators.Count == 0)
                {
                    var compound = _temp as CompoundSelector ?? [_temp];

                    compound.Add(selector);
                    _temp = compound;
                }
                else
                {
                    _complex ??= new ComplexSelector();

                    var combinator = GetCombinator();
                    _complex.AppendSelector(_temp, combinator);
                    _temp = WrapPseudoElement(selector);
                }
            }
            else
            {
                _pendingLeadingCombinator = _combinators.Count > 0 ? GetCombinator() : Combinator.Descendent;
                _combinators.Clear();
                _temp = selector;
            }
        }

        // CssData.DoesSelectorMatch(CompoundSelector, box) is the only place that synthesizes
        // ::before/::after (and ::marker) child boxes as a match side effect, and it only runs for a
        // pseudo-element that's the last member of a CompoundSelector. A pseudo-element preceded by a
        // combinator (e.g. "E :after", with whitespace) would otherwise become a bare, unwrapped _temp
        // here - which CssData's ComplexSelector subject-match dispatches straight to the plain
        // DoesSelectorMatch(PseudoElementSelector, box) overload (which only checks whether the flag is
        // already set, never sets it), so the pseudo-element box would never actually get created.
        // Wrapping it in a single-member CompoundSelector as soon as it becomes a standalone selector
        // routes it through the one, already-correct synthesis path instead of needing a second
        // implementation of the same logic in CssData.
        //
        // Deliberately NOT applied in the other "_temp == null" branch above (a pseudo-element with no
        // combinator at all, i.e. it's the entire selector - "*:before" written as bare ":before"): that
        // shape has no ancestor restriction, so synthesizing on every match would mean synthesizing on
        // literally every element in the document. The UA stylesheet's own
        // ":before, :after { white-space: pre-line }" rule (CssDefaults.cs) is exactly this shape and
        // relies on the existing non-synthesizing behavior - it exists to style already-synthesized
        // pseudo-element boxes, not to create one on every element.
        private static ISelector WrapPseudoElement(ISelector selector) =>
            selector is PseudoElementSelector ? new CompoundSelector { selector } : selector;

        private Combinator GetCombinator()
        {
            while (_combinators.Count > 1 && _combinators.Peek() == Combinator.Descendent) _combinators.Pop();

            if (_combinators.Count <= 1) return _combinators.Pop();

            var last = _combinators.Pop();
            var previous = _combinators.Pop();
            if (last == Combinator.Child && previous == Combinator.Child)
            {
                if (_combinators.Count == 0 || _combinators.Peek() != Combinator.Child)
                    last = Combinator.Descendent;
                else if (_combinators.Pop() == Combinator.Child) last = Combinator.Deep;
            }
            else if (last == Combinator.Namespace && previous == Combinator.Namespace)
            {
                last = Combinator.Column;
            }
            else
            {
                _combinators.Push(previous);
            }

            while (_combinators.Count > 0) _valid = _combinators.Pop() == Combinator.Descendent && _valid;

            return last;
        }

        private void Insert(Combinator combinator)
        {
            _combinators.Push(combinator);
        }

        private void OnDelim(Token token)
        {
            switch (token.Data[0])
            {
                case Symbols.Comma:
                    InsertOr();
                    _ready = false;
                    break;
                case Symbols.GreaterThan:
                    Insert(Combinator.Child);
                    _ready = false;
                    break;
                case Symbols.Plus:
                    Insert(Combinator.AdjacentSibling);
                    _ready = false;
                    break;
                case Symbols.Tilde:
                    Insert(Combinator.Sibling);
                    _ready = false;
                    break;
                case Symbols.Asterisk:
                    Insert(AllSelector.Create());
                    _ready = true;
                    break;
                case Symbols.Dot:
                    _state = State.Class;
                    _ready = false;
                    break;
                case Symbols.Pipe:
                    if (_combinators.Count > 0 && _combinators.Peek() == Combinator.Descendent)
                        Insert(TypeSelector.Create(string.Empty));
                    Insert(Combinator.Namespace);
                    _ready = false;
                    break;
                default:
                    _valid = false;
                    break;
            }
        }

        private ISelector GetPseudoElementFunction(Token arguments)
        {
            using var function = PseudoElementFunctions[arguments.Data.ToString()](this);
            _ready = false;

            // The end of the selector closes a function that is still open (CSS Syntax 3 §5.4.9: `::slotted(foo` is `::slotted(foo)`).
            _ = arguments.Arguments.Any(token => function.Finished(token));
            var sel = function.Produce();
            _ready = true;
            return sel;
        }

        private ISelector GetPseudoFunction(Token arguments)
        {
            var name = arguments.Data.ToString();
            if (!PseudoClassFunctions.TryGetValue(name, out var creator))
            {
                // A functional pseudo-class PeachPDF recognizes but can never match (`:host()`,
                // `:state()`, any vendor extension). Its argument is kept verbatim in the selector's
                // text - `arguments.ToValue()` is already "host(.a)" - and never interpreted, so there
                // is no argument grammar to get wrong. See UnmatchableSelectors.
                return UnmatchableSelectors.IsFunctionalPseudoClass(name)
                    ? PseudoClassSelector.Create(arguments.ToValue())
                    : null;
            }

            using var function = creator(this);
            _ready = false;
            // The raw (untrimmed) argument list - includes the terminal RoundBracketClose the pseudo-
            // class state machines below key off of to detect the end of their argument grammar.
            if (arguments.Arguments.Any(token => function.Finished(token)))
            {
                var sel = function.Produce();
                if (IsNested && function is NotFunctionState)
                {
                    sel = null;
                }
                _ready = true;
                return sel;
            }

            return null;
        }

        private SelectorConstructor CreateChild()
        {
            return Pool.NewSelectorConstructor(_attributeSelector, _pseudoClassSelector, _pseudoElementSelector);
        }

        private abstract class FunctionState : IDisposable
        {
            public virtual void Dispose()
            {
            }

            public bool Finished(Token token)
            {
                return OnToken(token);
            }

            public abstract ISelector Produce();
            protected abstract bool OnToken(Token token);
        }

        private sealed class NotFunctionState : FunctionState
        {
            private readonly SelectorConstructor _selector;

            public NotFunctionState(SelectorConstructor parent)
            {
                _selector = parent.CreateChild();
                _selector.IsNested = true;
            }

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _selector._state == State.Data)
                {
                    return true;
                }

                _selector.Apply(token);
                return false;

            }

            public override ISelector Produce()
            {
                var valid = _selector.IsValid;
                var sel = _selector.GetResult();
                return valid ? new NotSelector(sel) : null;
            }

            public override void Dispose()
            {
                base.Dispose();
                _selector.ToPool();
            }
        }

        private sealed class HasFunctionState : FunctionState
        {
            private readonly SelectorConstructor _nested;

            public HasFunctionState(SelectorConstructor parent)
            {
                _nested = parent.CreateChild();
            }

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _nested._state == State.Data)
                {
                    return true;
                }
                _nested.Apply(token);
                return false;

            }

            public override ISelector Produce()
            {
                var valid = _nested.IsValid;
                var sel = _nested.GetRelativeResult();

                return valid ? new HasSelector(sel) : null;
            }

            public override void Dispose()
            {
                base.Dispose();
                _nested.ToPool();
            }
        }

        private sealed class MatchesFunctionState : FunctionState
        {
            private readonly SelectorConstructor _selector;
            private readonly string _keyword;

            public MatchesFunctionState(SelectorConstructor parent, string keyword)
            {
                _selector = parent.CreateChild();
                _keyword = keyword;

                // :is() and :where() take a forgiving list; the legacy :-webkit-any() and :-moz-any() do not.
                _selector.Forgiving = keyword is "is" or "where";
            }

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _selector._state == State.Data)
                {
                    return true;
                }

                _selector.Apply(token);
                return false;

            }

            public override ISelector Produce()
            {
                _selector.FinishForgiving();

                // A forgiving list that kept nothing matches nothing (and is not an error).
                if (_selector.Forgiving && _selector.KeptAlternatives == 0)
                    return new MatchesSelector(new UnknownSelector(), _keyword);

                var valid = _selector.IsValid;
                var sel = _selector.GetResult();
                return valid ? new MatchesSelector(sel, _keyword) : null;
            }

            public override void Dispose()
            {
                base.Dispose();
                _selector.ToPool();
            }
        }

        private sealed class DirFunctionState : FunctionState
        {
            private bool _valid = true;
            private string _value;

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.Ident)
                {
                    _value = token.Data.ToString();
                }
                else if (token.Type == TokenType.RoundBracketClose)
                {
                    return true;
                }
                else if (token.Type != TokenType.Whitespace)
                {
                    _valid = false;
                }
                return false;
            }

            public override ISelector Produce()
            {
                if (!_valid || _value == null) return null;

                var code = PseudoClassNames.Dir.StylesheetFunction(_value);
                return PseudoClassSelector.Create(code);
            }
        }

        private sealed class LangFunctionState : FunctionState
        {
            private bool _valid = true;
            private string _value;

            protected override bool OnToken(Token token)
            {
                if (token.Type is TokenType.Ident or TokenType.String)
                {
                    _value = token.Data.ToString();
                }
                else if (token.Type == TokenType.RoundBracketClose)
                {
                    return true;
                }
                else if (token.Type != TokenType.Whitespace)
                {
                    _valid = false;
                }

                return false;
            }

            public override ISelector Produce()
            {
                if (!_valid || _value == null)
                {
                    return null;
                }
                return new LangSelector(_value);
            }
        }

        private sealed class ContainsFunctionState : FunctionState
        {
            private bool _valid = true;
            private string _value;

            protected override bool OnToken(Token token)
            {
                if (token.Type is TokenType.Ident or TokenType.String)
                {
                    _value = token.Data.ToString();
                }
                else if (token.Type == TokenType.RoundBracketClose)
                {
                    return true;
                }
                else if (token.Type != TokenType.Whitespace)
                {
                    _valid = false;
                }

                return false;
            }

            public override ISelector Produce()
            {
                if (!_valid || _value == null)
                {
                    return null;
                }
                var code = PseudoClassNames.Contains.StylesheetFunction(_value);
                return PseudoClassSelector.Create(code);

            }
        }

        private sealed class HostContextFunctionState : FunctionState
        {
            private readonly SelectorConstructor _selector;

            public HostContextFunctionState(SelectorConstructor parent)
            {
                _selector = parent.CreateChild();
            }

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _selector._state == State.Data)
                {
                    return true;
                }
                _selector.Apply(token);
                return false;

            }

            public override ISelector Produce()
            {
                var valid = _selector.IsValid;
                var sel = _selector.GetResult();
                if (!valid)
                {
                    return null;
                }

                return ShadowSelector.HostContext(sel);
            }

            public override void Dispose()
            {
                base.Dispose();
                _selector.ToPool();
            }
        }

        // :host(S): the host, when it matches the compound selector S.
        private sealed class HostFunctionState : FunctionState
        {
            private readonly SelectorConstructor _selector;

            public HostFunctionState(SelectorConstructor parent)
            {
                _selector = parent.CreateChild();
            }

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _selector._state == State.Data)
                {
                    return true;
                }
                _selector.Apply(token);
                return false;
            }

            public override ISelector Produce()
            {
                var valid = _selector.IsValid;
                var sel = _selector.GetResult();
                return valid ? ShadowSelector.Host(sel) : null;
            }

            public override void Dispose()
            {
                base.Dispose();
                _selector.ToPool();
            }
        }

        // ::slotted(S): an element assigned to a slot, when it matches the compound selector S.
        private sealed class SlottedFunctionState : FunctionState
        {
            private readonly SelectorConstructor _selector;

            public SlottedFunctionState(SelectorConstructor parent)
            {
                _selector = parent.CreateChild();
            }

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _selector._state == State.Data)
                {
                    return true;
                }
                _selector.Apply(token);
                return false;
            }

            public override ISelector Produce()
            {
                var valid = _selector.IsValid;
                var sel = _selector.GetResult();
                return valid ? ShadowSelector.Slotted(sel) : null;
            }

            public override void Dispose()
            {
                base.Dispose();
                _selector.ToPool();
            }
        }

        // ::part(name...): one or more identifiers, the names an element gives itself in its part attribute.
        private sealed class PartFunctionState : FunctionState
        {
            private readonly List<string> _names = [];
            private bool _valid = true;

            protected override bool OnToken(Token token)
            {
                if (token.Type == TokenType.Ident)
                {
                    _names.Add(token.Data.ToString());
                }
                else if (token.Type == TokenType.RoundBracketClose)
                {
                    return true;
                }
                else if (token.Type != TokenType.Whitespace)
                {
                    _valid = false;
                }
                return false;
            }

            public override ISelector Produce() => _valid && _names.Count > 0 ? ShadowSelector.Part(_names) : null;
        }

        private sealed class ChildFunctionState<T> : FunctionState
            where T : ChildSelector, ISelector, new()
        {
            private readonly SelectorConstructor _parent;
            private readonly bool _allowOf;
            private SelectorConstructor _nested;
            private int _offset;
            private int _sign;
            private ParseState _state;
            private int _step;
            private bool _valid;

            public ChildFunctionState(SelectorConstructor parent, bool withOptionalSelector = true)
            {
                _parent = parent;
                _allowOf = withOptionalSelector;
                _valid = true;
                _sign = 1;
                _state = ParseState.Initial;
            }

            public override ISelector Produce()
            {
                var invalid = !_valid || _nested is { IsValid: false };
                var sel = _nested?.ToPool() ?? AllSelector.Create();
                if (invalid)
                {
                    return null;
                }
                return new T().With(_step, _offset, sel);
            }

            protected override bool OnToken(Token token)
            {
                return _state switch
                {
                    ParseState.Initial => OnInitial(token),
                    ParseState.AfterInitialSign => OnAfterInitialSign(token),
                    ParseState.Offset => OnOffset(token),
                    ParseState.AfterOffsetSign => OnAfterOffsetSign(token),
                    ParseState.BeforeOf => OnBeforeOf(token),
                    _ => OnAfter(token)
                };
            }

            private bool OnAfterInitialSign(Token token)
            {
                switch (token.Type)
                {
                    case TokenType.Number:
                        return OnOffset(token);
                    case TokenType.Dimension:
                        {
                            var dim = token;
                            _valid = _valid && dim.Unit.Isi("n") && int.TryParse(token.Data, out _step);
                            _step *= _sign;
                            _sign = 1;
                            _state = ParseState.Offset;
                            return false;
                        }
                    case TokenType.Ident when token.Data.Isi("n"):
                        _step = _sign;
                        _sign = 1;
                        _state = ParseState.Offset;
                        return false;
                }

                if (_state == ParseState.Initial && token.Type == TokenType.Ident && token.Data.Isi("-n"))
                {
                    _step = -1;
                    _state = ParseState.Offset;
                    return false;
                }

                _valid = false;
                return token.Type == TokenType.RoundBracketClose;
            }

            private bool OnAfter(Token token)
            {
                if (token.Type == TokenType.RoundBracketClose && _nested._state == State.Data)
                {
                    return true;
                }
                _nested.Apply(token);
                return false;

            }

            private bool OnBeforeOf(Token token)
            {
                if (token.Type == TokenType.Whitespace) return false;
                if (token.Data.Isi(Keywords.Of))
                {
                    _valid = _allowOf;
                    _state = ParseState.AfterOf;
                    _nested = _parent.CreateChild();
                    return false;
                }

                if (token.Type == TokenType.RoundBracketClose) return true;
                _valid = false;
                return false;
            }

            private bool OnOffset(Token token)
            {
                switch (token.Type)
                {
                    case TokenType.Whitespace:
                        return false;
                    case TokenType.Delim when token.Data.IsOneOf("+", "-"):
                        // The An+B offset's sign is a standalone delim token when whitespace separates it
                        // from B - the "<n-dimension> ['+' | '-'] <signless-integer>" production of
                        // <a-n-plus-b> (CSS Syntax 3 §6.2); §6.1 gives `3n + 1` as a valid example. The
                        // compact form `10n+1` instead arrives as a single signed <number>, handled by the
                        // Number case below. Without this branch a spaced sign fell through to OnBeforeOf
                        // and invalidated the selector.
                        _sign = token.Data.Is("-") ? -1 : 1;
                        _state = ParseState.AfterOffsetSign;
                        return false;
                    case TokenType.Number:
                        _valid = _valid && token.IsInteger && int.TryParse(token.Data, out _offset);
                        _offset *= _sign;
                        _state = ParseState.BeforeOf;
                        return false;
                    default:
                        return OnBeforeOf(token);
                }
            }

            private bool OnAfterOffsetSign(Token token)
            {
                switch (token.Type)
                {
                    case TokenType.Whitespace:
                        return false;
                    case TokenType.Number when !token.Data.StartsWith("+") && !token.Data.StartsWith("-"):
                        // The production requires a <signless-integer> here, defined as "a <number-token>
                        // with its type flag set to integer, and no sign character" (CSS Syntax 3 §6.2), so
                        // `10n + -1` and `10n + +1` are invalid - §6.1 lists `3n + -6` as an invalid example.
                        _valid = _valid && token.IsInteger && int.TryParse(token.Data, out _offset);
                        _offset *= _sign;
                        _state = ParseState.BeforeOf;
                        return false;
                    default:
                        _valid = false;
                        return token.Type == TokenType.RoundBracketClose;
                }
            }

            private bool OnInitial(Token token)
            {
                if (token.Type == TokenType.Whitespace) return false;
                if (token.Data.Isi(Keywords.Odd))
                {
                    _state = ParseState.BeforeOf;
                    _step = 2;
                    _offset = 1;
                    return false;
                }

                if (token.Data.Isi(Keywords.Even))
                {
                    _state = ParseState.BeforeOf;
                    _step = 2;
                    _offset = 0;
                    return false;
                }

                if (token.Type == TokenType.Delim && token.Data.IsOneOf("+", "-"))
                {
                    _sign = token.Data.Is("-") ? -1 : +1;
                    _state = ParseState.AfterInitialSign;
                    return false;
                }

                return OnAfterInitialSign(token);
            }

            private enum ParseState : byte
            {
                Initial,
                AfterInitialSign,
                Offset,
                AfterOffsetSign,
                BeforeOf,
                AfterOf
            }
        }
    }
}