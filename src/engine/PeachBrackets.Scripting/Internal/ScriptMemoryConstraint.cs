using Jint;
using Jint.Runtime;
using System;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// Jint's memory limit, less what the document's engine allocated while it answered the script's layout reads (<see cref="PeachBrackets.ScriptHosting.ScriptHostServices.EngineWorkBytes"/>):
/// loading and laying out the page again on every read is not the script allocating, and a script that measures in a loop would otherwise be stopped for it.
/// </summary>
internal sealed class ScriptMemoryConstraint(long limit, Func<long> engineWork) : Constraint
{
    private long _initial;
    private long _engineWorkAtReset;

    /// <summary>The engine this limits, so the message can say where in the script it was stopped.</summary>
    public Engine? Engine { get; set; }

    public override void Reset()
    {
        _initial = GC.GetAllocatedBytesForCurrentThread();
        _engineWorkAtReset = engineWork();
    }

    public override void Check()
    {
        var used = GC.GetAllocatedBytesForCurrentThread() - _initial - (engineWork() - _engineWorkAtReset);
        if (used > limit)
            throw new MemoryLimitExceededException($"Script has allocated {used} but is limited to {limit}" + (Engine?.Advanced.StackTrace is { Length: > 0 } stack ? " at " + stack.ReplaceLineEndings(" < ") : string.Empty));
    }
}
