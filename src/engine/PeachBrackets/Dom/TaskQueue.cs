using System;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

/// <summary>
/// The tasks a document queues for later, after the script that asked for them has finished (the standard's "queue an element task"): the <c>toggle</c> event of a popover is one. A host that has
/// an event loop gives <see cref="Scheduler"/> and runs <see cref="RunPending"/> from it; one that has not calls <see cref="RunPending"/> when it wants them done. After each task the
/// document's microtasks are given their checkpoint, as the standard's "clean up after running script" does.
/// </summary>
public sealed class TaskQueue
{
    private readonly Queue<Action> _queue = new();
    private readonly Func<MicrotaskQueue> _microtasks;
    private bool _running;

    internal TaskQueue(Func<MicrotaskQueue> microtasks) => _microtasks = microtasks;

    /// <summary>Told when the queue goes from empty to having something, so the host can arrange a run of <see cref="RunPending"/> on its event loop. Null when the host runs them itself.</summary>
    public Action<Action>? Scheduler { get; set; }

    /// <summary>Whether nothing is waiting.</summary>
    public bool IsEmpty => _queue.Count == 0;

    /// <summary>Queues a task.</summary>
    /// <param name="task">what to run</param>
    public void Enqueue(Action task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var wasEmpty = _queue.Count == 0;
        _queue.Enqueue(task);
        if (wasEmpty && !_running)
        {
            Scheduler?.Invoke(RunPending);
        }
    }

    /// <summary>Runs the tasks that are queued now, one after another, with a microtask checkpoint after each; the ones they queue wait for the next run. The first exception is thrown once they have all run.</summary>
    public void RunPending()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        Exception? failure = null;
        try
        {
            for (var remaining = _queue.Count; remaining > 0 && _queue.Count > 0; remaining--)
            {
                try
                {
                    _queue.Dequeue()();
                    _microtasks().PerformCheckpoint();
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

        if (_queue.Count > 0)
        {
            Scheduler?.Invoke(RunPending);
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }
}
