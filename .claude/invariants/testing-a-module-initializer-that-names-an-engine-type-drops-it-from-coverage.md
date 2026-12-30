# A module initializer that names an engine type drops that assembly from the coverage report

A test project must not name a type of an assembly it measures from a `[ModuleInitializer]`. Code that has to run before the tests goes in an
`ITestPipelineStartup` (`PeachBrackets.Engine.Tests/TestSupport/EngineTestDefaults.cs`), which xunit calls before discovery.

**Why.** With `--coverlet` the test program starts twice: first as a controller, which instruments the assemblies beside it, then as the process that runs the
tests. A module initializer runs in both. Coverlet leaves out an assembly the controller has already loaded, and on Windows the loaded file is locked as well.
Compiling the initializer is enough to load it, so a condition around the code (`if (OperatingSystem.IsMacOS())`) does not help. Moving the code to
a method that is not inlined helps only where the condition is false. xunit's pipeline startup runs in the second process alone.

**Symptom.** Every test passes, and the Cobertura report has no `<package>` for the assembly. From 2026-11-05 to 2026-12-29 the engine tests' report had no
`PeachBrackets` or `PeachDrawing.Text`, so the diff-coverage gate counted lines that only engine tests run as missed.

**Check.** `grep -r --include='*.cobertura.*.xml' '<package name' coverage` after a run with `--coverlet`.
