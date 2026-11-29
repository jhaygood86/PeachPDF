using Jint;
using Jint.Runtime;
using System;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// Jint's memory limit, less what the document's engine allocated while it answered the script's layout reads (<see cref="PeachBrackets.ScriptHosting.ScriptDocument.EngineWorkBytes"/>):
/// loading and laying out the page again on every read is not the script allocating, and a script that measures in a loop would otherwise be stopped for it.
/// </summary>
internal sealed class ScriptMemoryConstraint(long limit, Func<long> engineWork) : Constraint
{
    private long _initial;
    private long _engineWorkAtReset;

    public override void Reset()
    {
        _initial = GC.GetAllocatedBytesForCurrentThread();
        _engineWorkAtReset = engineWork();
    }

    public override void Check()
    {
        var used = GC.GetAllocatedBytesForCurrentThread() - _initial - (engineWork() - _engineWorkAtReset);
        if (used > limit)
            throw new MemoryLimitExceededException($"Script has allocated {used} but is limited to {limit}");
    }
}
