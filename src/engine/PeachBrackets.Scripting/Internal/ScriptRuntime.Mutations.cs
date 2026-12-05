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

namespace PeachBrackets.Scripting.Internal;

/// <summary>A <c>MutationObserver</c> as a script sees it: the face of the DOM's own observer, which tells the script's callback.</summary>
internal sealed class ObserverObject : ObjectInstance
{
    public ObserverObject(Engine engine, ObjectInstance prototype, JsValue callback, Action<ObserverObject, IReadOnlyList<MutationRecord>> deliver) : base(engine)
    {
        Prototype = prototype;
        Callback = callback;
        Core = new PeachBrackets.Dom.MutationObserver((records, _) => deliver(this, records));
    }

    public JsValue Callback { get; }

    public PeachBrackets.Dom.MutationObserver Core { get; }
}

internal sealed partial class ScriptRuntime
{
    private ObjectInstance MutationObserverPrototype = null!;
    private ObjectInstance MutationRecordPrototype = null!;
    private readonly HashSet<DomDocument> _watched = [];
    private JsValue? _queueMicrotask;

    private void WatchDocument(DomDocument document)
    {
        if (!_watched.Add(document) || !ClaimDocument(document))
            return;

        document.Mutated += OnMutated;

        // The standard's microtask: the checkpoint runs with the script's own promise jobs, after the script that made the change.
        document.Microtasks.Scheduler = checkpoint =>
        {
            _queueMicrotask ??= Engine.Evaluate("(function (f) { Promise.resolve().then(f); })");
            _queueMicrotask.Call(JsValue.Undefined, [Js.Function(Engine, "notify", 0, (_, _) =>
            {
                checkpoint();
                return JsValue.Undefined;
            })]);
        };

        // The standard's tasks (a popover's toggle event) run on the timer clock, after the script that queued them.
        document.Tasks.Scheduler = run => AddTimer(Js.Function(Engine, "task", 0, (_, _) =>
        {
            run();
            return JsValue.Undefined;
        }), 0, [], repeat: false, frame: false);
    }

    private void InstallMutationObserver()
    {
        var objectPrototype = Engine.Intrinsics.Object.PrototypeObject;
        MutationRecordPrototype = new JsObject(Engine) { Prototype = objectPrototype };
        Tag(MutationRecordPrototype, "MutationRecord");
        Define(Engine.Global, "MutationRecord", Js.Constructor(Engine, "MutationRecord", MutationRecordPrototype, 0, (_, _, _) => throw TypeError("Illegal constructor")));

        MutationObserverPrototype = new JsObject(Engine) { Prototype = objectPrototype };
        Tag(MutationObserverPrototype, "MutationObserver");
        Define(Engine.Global, "MutationObserver", Js.Constructor(Engine, "MutationObserver", MutationObserverPrototype, 1, (_, args, _) =>
        {
            if (!Js.IsCallable(Js.Arg(args, 0)))
                throw TypeError("The callback provided as parameter 1 is not a function.");

            return new ObserverObject(Engine, MutationObserverPrototype, args[0], DeliverTo);
        }));

        ObserverObject Observer(JsValue self) => self as ObserverObject ?? throw TypeError("Illegal invocation");

        Js.Method(Engine, MutationObserverPrototype, "observe", 1, (self, args) =>
        {
            var observer = Observer(self);
            if (Js.Arg(args, 0) is not NodeObject target)
                throw TypeError("The parameter 1 is not of type 'Node'.");

            var options = ReadOptions(Js.Arg(args, 1));
            try
            {
                observer.Core.Observe(target.Node, options);
            }
            catch (ArgumentException error)
            {
                throw TypeError(error.Message.Split('(')[0].Trim());
            }

            return JsValue.Undefined;
        });
        Js.Method(Engine, MutationObserverPrototype, "disconnect", 0, (self, _) =>
        {
            Observer(self).Core.Disconnect();
            return JsValue.Undefined;
        });
        Js.Method(Engine, MutationObserverPrototype, "takeRecords", 0, (self, _) =>
            Js.Array(Engine, [.. Observer(self).Core.TakeRecords().Select(MakeRecord)]));
    }

    private MutationObserverInit ReadOptions(JsValue value)
    {
        if (value is not ObjectInstance bag)
        {
            if (value.IsUndefined())
                throw TypeError("The options must have childList, attributes or characterData set.");

            throw TypeError("The options are not an object.");
        }

        bool? Flag(string name) => bag.HasProperty(name) && !bag.Get(name).IsUndefined() ? TypeConverter.ToBoolean(bag.Get(name)) : null;

        IReadOnlyList<string>? filter = null;
        if (bag.HasProperty("attributeFilter") && bag.Get("attributeFilter") is { } list && !list.IsUndefined())
        {
            var array = list as ObjectInstance ?? throw TypeError("The attribute filter is not a sequence.");
            var length = (int)TypeConverter.ToNumber(array.Get("length"));
            filter = [.. Enumerable.Range(0, length).Select(i => Js.AsText(array.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture))))];
        }

        return new MutationObserverInit
        {
            ChildList = Flag("childList") ?? false,
            Attributes = Flag("attributes"),
            CharacterData = Flag("characterData"),
            Subtree = Flag("subtree") ?? false,
            AttributeOldValue = Flag("attributeOldValue"),
            CharacterDataOldValue = Flag("characterDataOldValue"),
            AttributeFilter = filter,
        };
    }

    // A change was made: what the runtime keeps up to date (the observers are the DOM's own).
    private void OnMutated(MutationRecord mutation)
    {
        if (mutation.Kind == MutationKind.Attributes && string.Equals(mutation.AttributeName, "id", StringComparison.OrdinalIgnoreCase) && ReferenceEquals(DocumentOf(mutation.Target), Document))
            NameElement(mutation.Target);

        HandleImageMutation(mutation);
        HandleFrameMutation(mutation);
        HandleFrameAttributeMutation(mutation);
    }

    private JsValue MakeRecord(MutationRecord record)
    {
        var made = new JsObject(Engine) { Prototype = MutationRecordPrototype };
        void Set(string name, JsValue value) => made.FastSetProperty(name, new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable));
        DomNode Node(PeachBrackets.Dom.Node node) => AsNode(node)!;

        Set("type", Js.Str(record.Kind switch
        {
            MutationKind.ChildList => "childList",
            MutationKind.Attributes => "attributes",
            _ => "characterData",
        }));
        Set("target", Wrap(Node(record.Target)));
        Set("addedNodes", WrapList(record.AddedNodes.Select(Node).ToList()));
        Set("removedNodes", WrapList(record.RemovedNodes.Select(Node).ToList()));
        Set("previousSibling", WrapOrNull(record.PreviousSibling is { } previous ? Node(previous) : null));
        Set("nextSibling", WrapOrNull(record.NextSibling is { } next ? Node(next) : null));
        Set("attributeName", record.AttributeName is null ? JsValue.Null : Js.Str(record.AttributeName));
        Set("attributeNamespace", record.Kind == MutationKind.Attributes && record.AttributeNamespace is { } ns ? Js.Str(ns) : JsValue.Null);
        Set("oldValue", record.OldValue is null ? JsValue.Null : Js.Str(record.OldValue));
        return made;
    }

    // The DOM tells an observer the changes it saw: its script callback gets them in one call.
    private void DeliverTo(ObserverObject observer, IReadOnlyList<MutationRecord> records)
    {
        var array = Js.Array(Engine, [.. records.Select(MakeRecord)]);
        try
        {
            Call(observer.Callback, observer, array, observer);
        }
        catch (Exception error) when (IsScriptFailure(error))
        {
            ReportError(error);
        }
    }
}
