using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>What a <see cref="MutationObserver"/> is asked to watch (the standard's <c>MutationObserverInit</c>). A flag left null was not given, which matters: giving an attribute option implies <see cref="Attributes"/>.</summary>
public sealed class MutationObserverInit
{
    /// <summary>Whether nodes added to or removed from the children of the target are reported.</summary>
    public bool ChildList { get; init; }

    /// <summary>Whether changes to the attributes of the target are reported.</summary>
    public bool? Attributes { get; init; }

    /// <summary>Whether changes to the data of the target are reported.</summary>
    public bool? CharacterData { get; init; }

    /// <summary>Whether what is below the target is watched too.</summary>
    public bool Subtree { get; init; }

    /// <summary>Whether an attribute change carries the value the attribute had.</summary>
    public bool? AttributeOldValue { get; init; }

    /// <summary>Whether a data change carries the data there was.</summary>
    public bool? CharacterDataOldValue { get; init; }

    /// <summary>The names of the (no-namespace) attributes that are reported; null for all of them.</summary>
    public IReadOnlyList<string>? AttributeFilter { get; init; }
}

/// <summary>Receives the changes an observer saw.</summary>
/// <param name="records">the changes, oldest first</param>
/// <param name="observer">the observer</param>
public delegate void MutationCallback(IReadOnlyList<MutationRecord> records, MutationObserver observer);

// What was asked once the rules about which flags imply which are applied.
internal sealed record MutationOptions(bool ChildList, bool Attributes, bool CharacterData, bool Subtree, bool AttributeOldValue, bool CharacterDataOldValue, IReadOnlyList<string>? AttributeFilter);

// An observer's interest in a node. A transient one is made for a node that was removed from a watched subtree, so the changes to it are still seen until the records are delivered.
internal sealed class MutationRegistration(MutationObserver observer, Node target, MutationOptions options, MutationRegistration? source = null)
{
    internal MutationObserver Observer { get; } = observer;

    internal Node Target { get; } = target;

    internal MutationOptions Options { get; set; } = options;

    internal MutationRegistration? Source { get; } = source;
}

/// <summary>Watches nodes for changes and gets the changes told in batches (the DOM Standard's <c>MutationObserver</c>).</summary>
/// <remarks>
/// The changes are delivered after the code that made them, as the standard's microtask: when the host performs a checkpoint of <see cref="Document.Microtasks"/>, or calls
/// <see cref="Document.DeliverMutationRecords"/>. <see cref="TakeRecords"/> takes what is waiting without either.
/// </remarks>
public sealed class MutationObserver
{
    private readonly MutationCallback _callback;

    /// <summary>Makes an observer.</summary>
    /// <param name="callback">told the changes, after the code that made them</param>
    public MutationObserver(MutationCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
    }

    internal List<MutationRegistration> Registrations { get; } = [];

    internal List<MutationRecord> Queue { get; } = [];

    /// <summary>Starts watching a node, or changes what is watched on it when the observer already watches it.</summary>
    /// <param name="target">the node</param>
    /// <param name="options">what to watch</param>
    /// <exception cref="ArgumentException">the options ask for nothing, or contradict each other</exception>
    public void Observe(Node target, MutationObserverInit options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        var resolved = Resolve(options);

        var existing = Registrations.FirstOrDefault(r => r.Source is null && ReferenceEquals(r.Target, target));
        if (existing is not null)
        {
            foreach (var transient in Registrations.Where(r => ReferenceEquals(r.Source, existing)).ToArray())
            {
                Registrations.Remove(transient);
                transient.Target.MutationRegistrations?.Remove(transient);
            }

            existing.Options = resolved;
            return;
        }

        var registration = new MutationRegistration(this, target, resolved);
        Registrations.Add(registration);
        (target.MutationRegistrations ??= []).Add(registration);
    }

    private static MutationOptions Resolve(MutationObserverInit init)
    {
        var attributes = init.Attributes;
        var characterData = init.CharacterData;
        if (attributes is null && (init.AttributeOldValue is not null || init.AttributeFilter is not null))
        {
            attributes = true;
        }

        if (characterData is null && init.CharacterDataOldValue is not null)
        {
            characterData = true;
        }

        if (!init.ChildList && attributes != true && characterData != true)
        {
            throw new ArgumentException("The options must have childList, attributes or characterData set.", nameof(init));
        }

        if (init.AttributeOldValue == true && attributes == false)
        {
            throw new ArgumentException("attributeOldValue needs attributes.", nameof(init));
        }

        if (init.AttributeFilter is not null && attributes == false)
        {
            throw new ArgumentException("attributeFilter needs attributes.", nameof(init));
        }

        if (init.CharacterDataOldValue == true && characterData == false)
        {
            throw new ArgumentException("characterDataOldValue needs characterData.", nameof(init));
        }

        return new MutationOptions(init.ChildList, attributes == true, characterData == true, init.Subtree, init.AttributeOldValue == true, init.CharacterDataOldValue == true, init.AttributeFilter);
    }

    /// <summary>Stops watching everything, and drops the changes that were waiting.</summary>
    public void Disconnect()
    {
        foreach (var registration in Registrations)
        {
            registration.Target.MutationRegistrations?.Remove(registration);
        }

        Registrations.Clear();
        Queue.Clear();
    }

    /// <summary>Takes the changes that are waiting, so the callback is not told them.</summary>
    /// <returns>the changes, oldest first</returns>
    public IReadOnlyList<MutationRecord> TakeRecords()
    {
        var taken = Queue.ToArray();
        Queue.Clear();
        return taken;
    }

    internal void Invoke(IReadOnlyList<MutationRecord> records) => _callback(records, this);
}

public sealed partial class Document
{
    private readonly List<MutationObserver> _observersToNotify = [];
    private bool _deliveryQueued;

    /// <summary>
    /// The microtasks of this document: the delivery of the changes observers saw is one, queued after the first change and run at the next checkpoint (<see cref="MicrotaskQueue.PerformCheckpoint"/>).
    /// Documents of one page share a queue by being given the same one.
    /// </summary>
    public MicrotaskQueue Microtasks { get; set; } = new();

    private TaskQueue? _tasks;

    /// <summary>The tasks of this document: what the standard queues to run after the current script (the <c>toggle</c> event of a popover). A host runs them with <see cref="TaskQueue.RunPending"/>.</summary>
    public TaskQueue Tasks => _tasks ??= new TaskQueue(() => Microtasks);

    // The standard's "queue a mutation record": every observer that watches the target, or something above it that watches what is below, is given the record.
    private void QueueMutationRecord(MutationRecord record)
    {
        List<(MutationObserver Observer, bool OldValue)>? interested = null;
        for (Node? node = record.Target; node is not null; node = node.ParentNode)
        {
            if (node.MutationRegistrations is not { Count: > 0 } registrations)
            {
                continue;
            }

            foreach (var registration in registrations.ToArray())
            {
                var o = registration.Options;
                if (!ReferenceEquals(node, record.Target) && !o.Subtree)
                {
                    continue;
                }

                var matches = record.Kind switch
                {
                    MutationKind.ChildList => o.ChildList,
                    MutationKind.Attributes => o.Attributes && (o.AttributeFilter is null || (record.AttributeNamespace is null && o.AttributeFilter.Contains(record.AttributeName!))),
                    _ => o.CharacterData,
                };

                if (!matches)
                {
                    continue;
                }

                var wantsOld = record.Kind == MutationKind.Attributes ? o.AttributeOldValue : record.Kind == MutationKind.CharacterData && o.CharacterDataOldValue;
                interested ??= [];
                var at = interested.FindIndex(i => ReferenceEquals(i.Observer, registration.Observer));
                if (at < 0)
                {
                    interested.Add((registration.Observer, wantsOld));
                }
                else if (wantsOld)
                {
                    interested[at] = (registration.Observer, true);
                }
            }
        }

        // A removed node stays watched by whoever watched what it was in, until the records are delivered (the standard's removing steps).
        if (record.Kind == MutationKind.ChildList && record.RemovedNodes.Count > 0)
        {
            for (Node? node = record.Target; node is not null; node = node.ParentNode)
            {
                if (node.MutationRegistrations is not { Count: > 0 } registrations)
                {
                    continue;
                }

                foreach (var registration in registrations.ToArray())
                {
                    if (!registration.Options.Subtree)
                    {
                        continue;
                    }

                    foreach (var removed in record.RemovedNodes)
                    {
                        var transient = new MutationRegistration(registration.Observer, removed, registration.Options, registration.Source ?? registration);
                        registration.Observer.Registrations.Add(transient);
                        (removed.MutationRegistrations ??= []).Add(transient);
                    }
                }
            }
        }

        if (interested is null)
        {
            return;
        }

        foreach (var (observer, oldValue) in interested)
        {
            observer.Queue.Add(oldValue || record.OldValue is null ? record : record with { OldValue = null });
            if (!_observersToNotify.Contains(observer))
            {
                _observersToNotify.Add(observer);
            }
        }

        if (!_deliveryQueued)
        {
            _deliveryQueued = true;
            Microtasks.Enqueue(DeliverMutationRecords);
        }
    }

    /// <summary>Tells each observer the changes it saw since it was last told (the standard's "notify mutation observers"). Does nothing when there are none.</summary>
    public void DeliverMutationRecords()
    {
        _deliveryQueued = false;
        var observers = _observersToNotify.ToArray();
        _observersToNotify.Clear();
        Exception? failure = null;
        foreach (var observer in observers)
        {
            foreach (var transient in observer.Registrations.Where(r => r.Source is not null).ToArray())
            {
                observer.Registrations.Remove(transient);
                transient.Target.MutationRegistrations?.Remove(transient);
            }

            if (observer.Queue.Count == 0)
            {
                continue;
            }

            var records = observer.Queue.ToArray();
            observer.Queue.Clear();
            try
            {
                observer.Invoke(records);
            }
            catch (Exception error)
            {
                failure ??= error;
            }
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }
}

public abstract partial class Node
{
    internal List<MutationRegistration>? MutationRegistrations { get; set; }
}

/// <summary>
/// The standard's microtask queue: actions that run after the code that is running, in the order they were queued, when the host performs a checkpoint. The host chooses when that is (after
/// each callback or event it runs, or by handing <see cref="Scheduler"/> something that posts it to its own loop).
/// </summary>
public sealed class MicrotaskQueue
{
    private readonly Queue<Action> _queue = new();
    private bool _running;

    /// <summary>Told when the queue goes from empty to having something, so the host can arrange a checkpoint (post it to a <see cref="System.Threading.SynchronizationContext"/>, say). Null when the host performs checkpoints itself.</summary>
    public Action<Action>? Scheduler { get; set; }

    /// <summary>Whether nothing is waiting.</summary>
    public bool IsEmpty => _queue.Count == 0;

    /// <summary>Queues an action.</summary>
    /// <param name="microtask">what to run</param>
    public void Enqueue(Action microtask)
    {
        ArgumentNullException.ThrowIfNull(microtask);
        var wasEmpty = _queue.Count == 0;
        _queue.Enqueue(microtask);
        if (wasEmpty && !_running)
        {
            Scheduler?.Invoke(PerformCheckpoint);
        }
    }

    /// <summary>Runs what is queued, and what that queues, until nothing is left (the standard's "perform a microtask checkpoint"). A checkpoint inside a checkpoint does nothing. The first exception is thrown once the queue is empty.</summary>
    public void PerformCheckpoint()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        Exception? failure = null;
        try
        {
            while (_queue.Count > 0)
            {
                try
                {
                    _queue.Dequeue()();
                }
                catch (Exception error)
                {
                    failure ??= error;
                }
            }
        }
        finally
        {
            _running = false;
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }
}
