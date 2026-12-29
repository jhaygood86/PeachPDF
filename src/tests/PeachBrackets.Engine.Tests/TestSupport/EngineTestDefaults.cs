using PeachBrackets.Html.Utils;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestPipelineStartup(typeof(PeachBrackets.Engine.Tests.TestSupport.EngineTestDefaults))]

namespace PeachBrackets.Engine.Tests.TestSupport
{
    /// <summary>
    /// Keeps the layout fixtures on the default font they were written against. On the Apple platforms the product's default font is the
    /// system font, San Francisco, a variable font with no separate bold face and no Hebrew, whose widths differ from Arial's; a fixture
    /// whose geometry, wrapping or hyphen is calibrated to Arial would then test the host instead of the engine. Where Arial is
    /// installed the default for these tests is Arial, as it was before the system font became the default. What the default is on each
    /// platform is tested directly, through <c>DefaultFontResolver.DetermineDefaultFont</c>.
    /// </summary>
    /// <remarks>
    /// This is a pipeline startup, not a module initializer, because of code coverage. With <c>--coverlet</c> the test program first runs as a controller that
    /// instruments the assemblies beside it and then starts the process that runs the tests. A module initializer runs in the controller too, and coverlet
    /// leaves out an assembly the controller has already loaded, so naming an engine type there drops the engine from the report. xunit calls this
    /// only in the process that runs the tests, before it discovers them.
    /// </remarks>
    public sealed class EngineTestDefaults : ITestPipelineStartup
    {
        public ValueTask StartAsync(IMessageSink diagnosticMessageSink)
        {
            KeepArialAsTheDefault();
            return default;
        }

        public ValueTask StopAsync() => default;

        private static void KeepArialAsTheDefault()
        {
            if ((OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst() || OperatingSystem.IsTvOS())
                && PeachDrawing.Text.FontSet.InstalledFamilyNames.Contains("Arial", StringComparer.OrdinalIgnoreCase))
            {
                DefaultFontResolver.DefaultFont = "Arial";
            }
        }
    }
}
