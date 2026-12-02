using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Scripting.Internal;

/// <summary>A <c>Range</c> as a script sees it: the face of a DOM range, whose points follow the tree.</summary>
internal sealed class RangeObject : ObjectInstance
{
    private readonly DomDocument _owner;

    public RangeObject(Engine engine, ObjectInstance prototype, PeachBrackets.Dom.Range core, DomDocument owner) : base(engine)
    {
        Prototype = prototype;
        Core = core;
        _owner = owner;
    }

    public PeachBrackets.Dom.Range Core { get; }

    public DomNode StartNode => Core.StartContainer;

    public int StartOffset => Core.StartOffset;

    public DomNode EndNode => Core.EndContainer;

    public int EndOffset => Core.EndOffset;

    public bool Collapsed => Core.Collapsed;

    public DomDocument Owner => _owner;
}

internal sealed partial class ScriptRuntime
{
    private ObjectInstance AbstractRangePrototype = null!;
    private ObjectInstance RangePrototype = null!;

    private static int LengthOf(DomNode node) => node switch
    {
        DomCharacterData data => data.Data.Length,
        DomDocumentType => 0,
        _ => node.ChildNodes.Count,
    };

    private static bool IsCharacterData(DomNode node) => node is DomCharacterData;

    private static DomNode RootOf(DomNode node)
    {
        while (node.ParentNode is { } parent)
            node = parent;

        return node;
    }

    private static int IndexOf(DomNode node) => node.ParentNode is { } parent ? parent.ChildNodes.ToList().IndexOf(node) : 0;

    private static bool IsInclusiveAncestor(DomNode ancestor, DomNode node)
    {
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    // Whether a comes before b in tree order (both in the same tree).
    private static bool Precedes(DomNode a, DomNode b)
    {
        if (ReferenceEquals(a, b))
            return false;

        var chainA = new List<DomNode>();
        for (var n = a; n is not null; n = n.ParentNode)
            chainA.Insert(0, n);

        var chainB = new List<DomNode>();
        for (var n = b; n is not null; n = n.ParentNode)
            chainB.Insert(0, n);

        var i = 0;
        while (i < chainA.Count && i < chainB.Count && ReferenceEquals(chainA[i], chainB[i]))
            i++;

        if (i == chainA.Count)
            return true;
        if (i == chainB.Count)
            return false;

        return IndexOf(chainA[i]) < IndexOf(chainB[i]);
    }

    // -1 when the first point is before the second, 0 when they are the same, 1 when it is after.
    private static int ComparePoints(DomNode nodeA, int offsetA, DomNode nodeB, int offsetB)
    {
        if (ReferenceEquals(nodeA, nodeB))
            return offsetA.CompareTo(offsetB);

        if (Precedes(nodeB, nodeA) && !IsInclusiveAncestor(nodeB, nodeA))
            return -ComparePoints(nodeB, offsetB, nodeA, offsetA);

        if (IsInclusiveAncestor(nodeA, nodeB))
        {
            var child = nodeB;
            while (!ReferenceEquals(child.ParentNode, nodeA))
                child = child.ParentNode!;

            return IndexOf(child) < offsetA ? 1 : -1;
        }

        if (IsInclusiveAncestor(nodeB, nodeA))
            return -ComparePoints(nodeB, offsetB, nodeA, offsetA);

        return -1;
    }

    private static bool IsContained(RangeObject range, DomNode node) =>
        ReferenceEquals(RootOf(node), RootOf(range.StartNode))
        && ComparePoints(node, 0, range.StartNode, range.StartOffset) > 0
        && ComparePoints(node, LengthOf(node), range.EndNode, range.EndOffset) < 0;

    private static bool IsPartiallyContained(RangeObject range, DomNode node) =>
        IsInclusiveAncestor(node, range.StartNode) != IsInclusiveAncestor(node, range.EndNode);

    private DomNode RangeNodeArg(JsValue[] args, int index) =>
        Js.Arg(args, index) is NodeObject node ? node.Node : throw TypeError("The argument is not a Node.");

    private RangeObject Rg(JsValue self) => self as RangeObject ?? throw TypeError("Illegal invocation");

    private static int OffsetArg(JsValue value) => (int)Math.Min(TypeConverter.ToUint32(value), int.MaxValue);

    // What a selection says is what is drawn: the single letter of an mi is its italic form (text-transform: math-auto), which the data of the text node is not.
    private string Rendered(DomNode node, string piece)
    {
        if (node.ParentNode is DomElement parent && piece.Length == 1 && node.Data!.Length == 1
            && string.Equals(parent.LocalName, "mi", StringComparison.OrdinalIgnoreCase)
            && ServicesOf(node).GetComputedValue(parent, "text-transform") == "math-auto"
            && ScriptHostServices.TryTransformMathAuto(piece, out var mapped))
            return mapped;

        return piece;
    }

    private string RangeText(RangeObject range, bool rendered = false)
    {
        string Piece(DomNode node, string data) => rendered ? Rendered(node, data) : data;

        var text = new StringBuilder();
        if (ReferenceEquals(range.StartNode, range.EndNode) && range.StartNode is DomText)
            return Piece(range.StartNode, range.StartNode.Data![range.StartOffset..range.EndOffset]);

        if (range.StartNode is DomText)
            text.Append(Piece(range.StartNode, range.StartNode.Data![range.StartOffset..]));

        var common = range.StartNode;
        while (!IsInclusiveAncestor(common, range.EndNode))
            common = common.ParentNode!;

        void Walk(DomNode node)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is DomText && IsContained(range, child))
                    text.Append(Piece(child, child.Data!));
                else if (child is not DomText)
                    Walk(child);
            }
        }

        Walk(common);
        if (range.EndNode is DomText && !ReferenceEquals(range.StartNode, range.EndNode))
            text.Append(Piece(range.EndNode, range.EndNode.Data![..range.EndOffset]));

        return text.ToString();
    }

    // What the DOM refuses as the standard's exceptions a script can catch.
    private T Dom<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (DomException error)
        {
            throw DomError(error.Name, error.Message);
        }
    }

    private Node DomNodeArg(JsValue[] args, int index) => RangeNodeArg(args, index);

    private RangeObject MakeRangeObject(PeachBrackets.Dom.Range core, DomDocument owner)
    {
        var face = new RangeObject(Engine, RangePrototype, core, owner);
        _rangeFaces.AddOrUpdate(core, face);
        return face;
    }

    private void InstallRanges()
    {
        var objectPrototype = Engine.Intrinsics.Object.PrototypeObject;
        AbstractRangePrototype = new JsObject(Engine) { Prototype = objectPrototype };
        RangePrototype = new JsObject(Engine) { Prototype = AbstractRangePrototype };
        Tag(AbstractRangePrototype, "AbstractRange");
        Tag(RangePrototype, "Range");

        var a = AbstractRangePrototype;
        Js.Accessor(Engine, a, "startContainer", self => Wrap(Rg(self).StartNode));
        Js.Accessor(Engine, a, "startOffset", self => Js.Num(Rg(self).StartOffset));
        Js.Accessor(Engine, a, "endContainer", self => Wrap(Rg(self).EndNode));
        Js.Accessor(Engine, a, "endOffset", self => Js.Num(Rg(self).EndOffset));
        Js.Accessor(Engine, a, "collapsed", self => Js.Bool(Rg(self).Collapsed));

        var p = RangePrototype;
        Js.Accessor(Engine, p, "commonAncestorContainer", self =>
        {
            var range = Rg(self);
            return Wrap(AsNode(range.Core.CommonAncestorContainer)!);
        });

        Js.Method(Engine, p, "setStart", 2, (self, args) =>
        {
            Dom(() => { Rg(self).Core.SetStart(DomNodeArg(args, 0), OffsetArg(Js.Arg(args, 1))); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "setEnd", 2, (self, args) =>
        {
            Dom(() => { Rg(self).Core.SetEnd(DomNodeArg(args, 0), OffsetArg(Js.Arg(args, 1))); return 0; });
            return JsValue.Undefined;
        });
        foreach (var (name, start, after) in new[] { ("setStartBefore", true, false), ("setStartAfter", true, true), ("setEndBefore", false, false), ("setEndAfter", false, true) })
        {
            var (isStart, isAfter) = (start, after);
            Js.Method(Engine, p, name, 1, (self, args) =>
            {
                Dom(() =>
                {
                    var core = Rg(self).Core;
                    var node = DomNodeArg(args, 0);
                    if (isStart)
                    {
                        if (isAfter) core.SetStartAfter(node); else core.SetStartBefore(node);
                    }
                    else if (isAfter)
                    {
                        core.SetEndAfter(node);
                    }
                    else
                    {
                        core.SetEndBefore(node);
                    }

                    return 0;
                });
                return JsValue.Undefined;
            });
        }

        Js.Method(Engine, p, "collapse", 0, (self, args) =>
        {
            Rg(self).Core.Collapse(args.Length > 0 && TypeConverter.ToBoolean(args[0]));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "selectNode", 1, (self, args) =>
        {
            Dom(() => { Rg(self).Core.SelectNode(DomNodeArg(args, 0)); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "selectNodeContents", 1, (self, args) =>
        {
            Dom(() => { Rg(self).Core.SelectNodeContents(DomNodeArg(args, 0)); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "compareBoundaryPoints", 2, (self, args) =>
        {
            var how = (int)(TypeConverter.ToUint32(Js.Arg(args, 0)) & 0xFFFF);
            var other = Js.Arg(args, 1) as RangeObject ?? throw TypeError("The argument is not a Range.");
            return Js.Num(Dom(() => Rg(self).Core.CompareBoundaryPoints((RangeBoundaryComparison)how, other.Core)));
        });
        Js.Method(Engine, p, "deleteContents", 0, (self, _) =>
        {
            Dom(() => { Rg(self).Core.DeleteContents(); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "extractContents", 0, (self, _) => Wrap(AsNode(Dom(() => Rg(self).Core.ExtractContents()))!));
        Js.Method(Engine, p, "cloneContents", 0, (self, _) => Wrap(AsNode(Dom(() => Rg(self).Core.CloneContents()))!));
        Js.Method(Engine, p, "insertNode", 1, (self, args) =>
        {
            Dom(() => { Rg(self).Core.InsertNode(DomNodeArg(args, 0)); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "surroundContents", 1, (self, args) =>
        {
            Dom(() => { Rg(self).Core.SurroundContents(DomNodeArg(args, 0)); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "cloneRange", 0, (self, _) => MakeRangeObject(Rg(self).Core.CloneRange(), Rg(self).Owner));
        Js.Method(Engine, p, "detach", 0, (_, _) => JsValue.Undefined);
        Js.Method(Engine, p, "isPointInRange", 2, (self, args) =>
            Js.Bool(Dom(() => Rg(self).Core.IsPointInRange(DomNodeArg(args, 0), OffsetArg(Js.Arg(args, 1))))));
        Js.Method(Engine, p, "comparePoint", 2, (self, args) =>
            Js.Num(Dom(() => Rg(self).Core.ComparePoint(DomNodeArg(args, 0), OffsetArg(Js.Arg(args, 1))))));
        Js.Method(Engine, p, "intersectsNode", 1, (self, args) => Js.Bool(Dom(() => Rg(self).Core.IntersectsNode(DomNodeArg(args, 0)))));
        Js.Method(Engine, p, "toString", 0, (self, _) => Js.Str(Rg(self).Core.ToString()));
        Js.Method(Engine, p, "createContextualFragment", 1, (self, args) =>
            args.Length == 0
                ? throw TypeError("Failed to execute 'createContextualFragment' on 'Range': 1 argument required, but only 0 present.")
                : Wrap(AsNode(Dom(() => Rg(self).Core.CreateContextualFragment(Js.AsText(Js.Arg(args, 0)))))!));

        var constructor = Js.Constructor(Engine, "Range", RangePrototype, 0, (_, _, _) => MakeRange(Document));
        foreach (var (name, value) in new[] { ("START_TO_START", 0), ("START_TO_END", 1), ("END_TO_END", 2), ("END_TO_START", 3) })
        {
            constructor.FastSetProperty(name, new PropertyDescriptor(Js.Num(value), PropertyFlag.AllForbidden));
            RangePrototype.FastSetProperty(name, new PropertyDescriptor(Js.Num(value), PropertyFlag.AllForbidden));
        }

        // The rectangles a range covers, from the layout: for text in one text node, one for each stretch of a line; otherwise the box of the element holding it.
        IReadOnlyList<(double X, double Y, double Width, double Height)> RangeRects(RangeObject range)
        {
            if (ReferenceEquals(range.StartNode, range.EndNode) && range.StartNode is DomText && range.StartNode.ParentNode is { } parent)
            {
                // The offsets are in the text node; the layout's are in all the text of the element, which may have several nodes.
                var before = parent.ChildNodes.TakeWhile(c => !ReferenceEquals(c, range.StartNode)).Where(c => c is DomText).Sum(c => c.Data!.Length);
                return [.. Services.GetTextRects(parent, before + range.StartOffset, before + range.EndOffset).Select(b => (b.X, b.Y, b.Width, b.Height))];
            }

            var holder = range.StartNode is DomElement ? range.StartNode : range.StartNode.ParentNode;
            return holder is null ? [] : [LayoutOf(holder)];
        }

        Js.Method(Engine, p, "getClientRects", 0, (self, _) => Js.Array(Engine, [.. RangeRects(Rg(self)).Select(r => RectObject(r))]));
        Js.Method(Engine, p, "getBoundingClientRect", 0, (self, _) =>
        {
            var rects = RangeRects(Rg(self));
            if (rects.Count == 0)
                return RectObject((0, 0, 0, 0));

            var (left, top) = (rects.Min(r => r.X), rects.Min(r => r.Y));
            return RectObject((left, top, rects.Max(r => r.X + r.Width) - left, rects.Max(r => r.Y + r.Height) - top));
        });
        Js.Method(Engine, DocumentPrototype, "caretPositionFromPoint", 2, (self, args) =>
        {
            if (args.Length < 2)
                throw TypeError("2 arguments required, but only " + args.Length + " present.");

            // The options are a dictionary: anything else that is given is not one.
            if (Js.Arg(args, 2) is var options && !options.IsUndefined() && !options.IsNull() && !options.IsObject())
                throw TypeError("The provided value is not of type 'CaretPositionFromPointOptions'.");

            var (x, y) = (Num(args, 0), Num(args, 1));
            if (!double.IsFinite(x) || !double.IsFinite(y) || Services.GetCaretAt(x, y) is not { } caret)
                return JsValue.Null;

            // The text node of the element the offset falls in.
            var offset = caret.Offset;
            DomNode? node = null;
            foreach (var child in caret.Element.ChildNodes.Where(c => c is DomText))
            {
                node = child;
                if (offset <= child.Data!.Length)
                    break;

                offset -= child.Data!.Length;
            }

            var result = Js.NewObject(Engine);
            Js.Value(result, "offsetNode", node is null ? Wrap(caret.Element) : Wrap(node));
            Js.Value(result, "offset", Js.Num(node is null ? 0 : Math.Min(offset, node.Data!.Length)));
            return result;
        });
        Define(Engine.Global, "Range", constructor);
        Define(Engine.Global, "AbstractRange", Js.Constructor(Engine, "AbstractRange", AbstractRangePrototype, 0, (_, _, _) => throw TypeError("Illegal constructor")));
        Js.Method(Engine, DocumentPrototype, "createRange", 0, (self, _) => MakeRange(D(self)));
    }

    private ObjectInstance SelectionPrototype = null!;
    private ObjectInstance? _selection;

    // A selection as a script sees it: the face of the document's own Selection.
    private sealed class SelectionObject : ObjectInstance
    {
        public SelectionObject(Engine engine, ObjectInstance prototype, PeachBrackets.Dom.Selection core) : base(engine)
        {
            Prototype = prototype;
            Core = core;
        }

        public PeachBrackets.Dom.Selection Core { get; }
    }

    // The face a range has: one object for as long as the range lives, so a page that added a range gets that object back.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PeachBrackets.Dom.Range, RangeObject> _rangeFaces = new();

    private RangeObject FaceOf(PeachBrackets.Dom.Range core) =>
        _rangeFaces.TryGetValue(core, out var face) ? face : MakeRangeObject(core, Document);

    private void InstallSelection()
    {
        SelectionPrototype = new JsObject(Engine) { Prototype = Engine.Intrinsics.Object.PrototypeObject };
        Tag(SelectionPrototype, "Selection");
        var p = SelectionPrototype;
        SelectionObject Sel(JsValue self) => self as SelectionObject ?? throw TypeError("Illegal invocation");
        PeachBrackets.Dom.Selection Core(JsValue self) => Sel(self).Core;

        JsValue NodeOrNull(PeachBrackets.Dom.Node? node) => node is not null && AsNode(node) is { } wrapped ? Wrap(wrapped) : JsValue.Null;

        Js.Accessor(Engine, p, "rangeCount", self => Js.Num(Core(self).RangeCount));
        Js.Accessor(Engine, p, "isCollapsed", self => Js.Bool(Core(self).IsCollapsed));
        Js.Accessor(Engine, p, "type", self => Js.Str(Core(self).Type));
        Js.Accessor(Engine, p, "direction", self => Js.Str(Core(self).Direction));
        Js.Accessor(Engine, p, "anchorNode", self => NodeOrNull(Core(self).AnchorNode));
        Js.Accessor(Engine, p, "anchorOffset", self => Js.Num(Core(self).AnchorOffset));
        Js.Accessor(Engine, p, "focusNode", self => NodeOrNull(Core(self).FocusNode));
        Js.Accessor(Engine, p, "focusOffset", self => Js.Num(Core(self).FocusOffset));
        Js.Method(Engine, p, "getRangeAt", 1, (self, args) => FaceOf(Dom(() => Core(self).GetRangeAt((int)Math.Min(TypeConverter.ToUint32(Js.Arg(args, 0)), int.MaxValue)))));
        Js.Method(Engine, p, "addRange", 1, (self, args) =>
        {
            var range = Js.Arg(args, 0) as RangeObject ?? throw TypeError("The argument is not a Range.");
            Core(self).AddRange(range.Core);
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "removeRange", 1, (self, args) =>
        {
            var range = Js.Arg(args, 0) as RangeObject ?? throw TypeError("The argument is not a Range.");
            Dom(() => { Core(self).RemoveRange(range.Core); return 0; });
            return JsValue.Undefined;
        });
        foreach (var name in new[] { "removeAllRanges", "empty" })
        {
            Js.Method(Engine, p, name, 0, (self, _) =>
            {
                Core(self).RemoveAllRanges();
                return JsValue.Undefined;
            });
        }

        foreach (var name in new[] { "collapse", "setPosition" })
        {
            Js.Method(Engine, p, name, 2, (self, args) =>
            {
                var node = Js.IsNullish(Js.Arg(args, 0)) ? null : DomNodeArg(args, 0);
                Dom(() => { Core(self).Collapse(node, OffsetArg(Js.Arg(args, 1))); return 0; });
                return JsValue.Undefined;
            });
        }

        Js.Method(Engine, p, "collapseToStart", 0, (self, _) => { Dom(() => { Core(self).CollapseToStart(); return 0; }); return JsValue.Undefined; });
        Js.Method(Engine, p, "collapseToEnd", 0, (self, _) => { Dom(() => { Core(self).CollapseToEnd(); return 0; }); return JsValue.Undefined; });
        Js.Method(Engine, p, "extend", 2, (self, args) =>
        {
            var node = DomNodeArg(args, 0);
            Dom(() => { Core(self).Extend(node, OffsetArg(Js.Arg(args, 1))); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "selectAllChildren", 1, (self, args) =>
        {
            var node = DomNodeArg(args, 0);
            Dom(() => { Core(self).SelectAllChildren(node); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "setBaseAndExtent", 4, (self, args) =>
        {
            var anchor = DomNodeArg(args, 0);
            var focus = DomNodeArg(args, 2);
            Dom(() => { Core(self).SetBaseAndExtent(anchor, OffsetArg(Js.Arg(args, 1)), focus, OffsetArg(Js.Arg(args, 3))); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "containsNode", 2, (self, args) =>
            Js.Bool(Core(self).ContainsNode(DomNodeArg(args, 0), TypeConverter.ToBoolean(Js.Arg(args, 1)))));
        Js.Method(Engine, p, "deleteFromDocument", 0, (self, _) =>
        {
            Dom(() => { Core(self).DeleteFromDocument(); return 0; });
            return JsValue.Undefined;
        });

        // What is drawn is what a selection says, which the data of the text nodes is not always (a letter of an mi is its italic form).
        Js.Method(Engine, p, "toString", 0, (self, _) => Js.Str(Core(self).Range is { } r ? RangeText(FaceOf(r), rendered: true) : string.Empty));

        Define(Engine.Global, "Selection", Js.Constructor(Engine, "Selection", SelectionPrototype, 0, (_, _, _) => throw TypeError("Illegal constructor")));
        Func<JsValue, JsValue[], JsValue> get = (_, _) => _selection ??= new SelectionObject(Engine, SelectionPrototype, Document.GetSelection());
        Js.Method(Engine, Engine.Global, "getSelection", 0, get);
        Js.Method(Engine, DocumentPrototype, "getSelection", 0, (self, _) =>
            ReferenceEquals(D(self), Document) ? get(self, []) : JsValue.Null);
    }

    private RangeObject MakeRange(DomNode node) => MakeRangeObject(DocumentOf(node).CreateRange(), DocumentOf(node));

    private JsValue InvokeMethod(JsValue self, string name, params JsValue[] args) =>
        ((ObjectInstance)self).Get(name).Call(self, args);
}
