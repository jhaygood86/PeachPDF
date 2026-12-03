using System.Threading;
#nullable disable

using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PeachBrackets.Css
{
    internal abstract class StylesheetNode : IStylesheetNode
    {
        private readonly List<IStylesheetNode> _children = [];

        protected void ReplaceAll(IStylesheetNode node)
        {
            Clear();
            StylesheetText = node.StylesheetText;
            foreach (var child in node.Children) AppendChild(child);
        }

        public StylesheetText StylesheetText { get; internal set; }

        private static int _mutations;

        /// <summary>Counts every change to the children of any stylesheet node, in the process: a cache of what a stylesheet holds is good while it has not moved.</summary>
        internal static int Mutations => Volatile.Read(ref _mutations);

        public IEnumerable<IStylesheetNode> Children => _children.AsEnumerable();

        /// <summary>
        /// The same children, indexable. <see cref="Children"/> hands the list back as
        /// <see cref="IEnumerable{T}"/>, so a LINQ query or a <c>foreach</c> over it boxes an
        /// enumerator every time — which matters for lookups that run per box per rule. Indexing
        /// this allocates nothing.
        /// </summary>
        protected IReadOnlyList<IStylesheetNode> ChildList => _children;

        public abstract void ToCss(TextWriter writer, IStyleFormatter formatter);

        public void AppendChild(IStylesheetNode child)
        {
            Setup(child);
            _children.Add(child);
            Interlocked.Increment(ref _mutations);
        }

        public void ReplaceChild(IStylesheetNode oldChild, IStylesheetNode newChild)
        {
            for (var i = 0; i < _children.Count; i++)
            {
                if (ReferenceEquals(oldChild, _children[i]))
                {
                    Teardown(oldChild);
                    Setup(newChild);
                    _children[i] = newChild;
                    Interlocked.Increment(ref _mutations);
                    return;
                }
            }
        }

        public void InsertBefore(IStylesheetNode referenceChild, IStylesheetNode child)
        {
            if (referenceChild != null)
            {
                var index = _children.IndexOf(referenceChild);
                InsertChild(index, child);
            }
            else
            {
                AppendChild(child);
            }
        }

        public void InsertChild(int index, IStylesheetNode child)
        {
            Setup(child);
            _children.Insert(index, child);
            Interlocked.Increment(ref _mutations);
        }

        public void RemoveChild(IStylesheetNode child)
        {
            Teardown(child);
            _children.Remove(child);
            Interlocked.Increment(ref _mutations);
        }

        public void Clear()
        {
            for (var i = _children.Count - 1; i >= 0; i--)
            {
                var child = _children[i];
                RemoveChild(child);
            }
        }

        private void Setup(IStylesheetNode child)
        {
            if (!(child is Rule rule)) return;
            rule.Owner = this as Stylesheet;
            rule.Parent = this as IRule;
        }

        private static void Teardown(IStylesheetNode child)
        {
            if (!(child is Rule rule)) return;
            rule.Parent = null;
            rule.Owner = null;
        }
    }
}