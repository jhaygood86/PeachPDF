# The engine tests count towards coverage again

`PeachBrackets.Engine.Tests` set the default font on Apple platforms from a `[ModuleInitializer]`. That loaded `PeachBrackets` and `PeachDrawing.Text` before
coverlet instrumented them, so both were missing from the report on every OS. The code is now an `ITestPipelineStartup`. The rule and the reason are in
[the invariant](../invariants/testing-a-module-initializer-that-names-an-engine-type-drops-it-from-coverage.md), which replaces the one that said engine tests
do not count towards the gate: a change in `src/engine/PeachBrackets/` no longer needs a second test in `PeachPDF.Tests` only for coverage.

Checked with the flags CI uses, on Windows: neither assembly was in the report before, and both are now. With the Apple condition forced to true they are
still there, and the code runs once, in the process that runs the tests. macOS itself was not run locally.

The suite takes longer with `--coverlet` than before, because the engine is now instrumented.
