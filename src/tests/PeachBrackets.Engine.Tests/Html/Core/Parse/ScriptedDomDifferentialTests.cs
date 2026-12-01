using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Parse;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The boxes of a page the scripts left as it was are made from the DOM they ran over, and are the boxes the parser that builds boxes made of the same markup with scripting on.
    /// </summary>
    public class ScriptedDomDifferentialTests
    {
        private static readonly string[] Pages =
        [
            "<!DOCTYPE html><html><head><title>t</title><script>var a = 1 < 2;</script><style>p { color: red }</style></head><body><p id=a>x<b>y</b></p><noscript><p>no</p></noscript></body></html>",
            "<p>a<template id=t><p>in</p><template><b>nested</b></template></template>b",
            "<div id=h><template shadowrootmode=open shadowrootclonable><b>s</b><slot></slot></template><i>light</i></div>",
            "<math><mi>x</mi><mtext>a <b>b</b></mtext></math><svg><title>t</title><foreignObject><div>d</div></foreignObject></svg>",
            "<table><tr><td>a<td>b</table><ul><li>a<li>b</ul><select><option>a<option>b</select><textarea>t</textarea>",
            "<canvas id=c width=10 height=10>fallback</canvas><canvas content=drawable><p>d</p></canvas><img src=a.png><input value=v><iframe src=x></iframe>",
            "<body><!-- c -->a<!-- d -->b<script>document.write('x')</script><noscript><img src=n.png></noscript></body>",
            "",
            "x",
        ];

        public static IEnumerable<object[]> PageIndexes() => Pages.Select((_, index) => new object[] { index });

        private static string Oracle(string html)
        {
            var root = HtmlParser.ParseDocument(html, out var mode, document: true, scripting: true);
            return BoxTreeDump.Of(root, mode, relaxed: true);
        }

        private static string ViaDom(string html, bool scripted)
        {
            var document = HtmlDomParser.ParseDocument(html, scripting: true);
            var root = LayoutTreeBuilder.Build(document, new LayoutTreeOptions { KeepTokenText = true, Scripted = scripted });
            return BoxTreeDump.Of(root, document.Mode, relaxed: true);
        }

        [Theory]
        [MemberData(nameof(PageIndexes))]
        public void TheDomMakesTheBoxesTheParserMade(int index)
        {
            var oracle = Oracle(Pages[index]);
            var actual = ViaDom(Pages[index], scripted: false);
            if (Environment.GetEnvironmentVariable("PEACH_DIFF_DIR") is { } dir)
            {
                File.WriteAllText(Path.Combine(dir, "scripted" + index + ".oracle.txt"), oracle);
                File.WriteAllText(Path.Combine(dir, "scripted" + index + ".dom.txt"), actual);
            }

            Assert.Equal(oracle, actual);
        }

        private static string? WptRoot()
        {
            var fromEnvironment = Environment.GetEnvironmentVariable("PEACH_WPT_DIR");
            if (fromEnvironment is not null && Directory.Exists(fromEnvironment)) return fromEnvironment;

            var known = @"C:\Users\jhayg\.peachbrackets-wpt-mathml\wpt\33926aca0f4313541f0ac5d67d4a4ab949d50b16";
            return Directory.Exists(known) ? known : null;
        }

        // (Four minutes in Debug: it runs only with PEACH_WPT_SWEEP=1.) Every HTML page of the directories the script tests of web-platform-tests live in (when a checkout is on this machine), parsed both ways.
        // PEACH_SCRIPTED=1 builds the boxes as the script host's own load does (templates not laid out), to list the pages that differ then; it asserts nothing.
        [Fact]
        public void TheWebPlatformTestsPagesAreTheSameBoxesBothWays()
        {
            if (Environment.GetEnvironmentVariable("PEACH_WPT_SWEEP") != "1" || WptRoot() is not { } root) return;

            var scripted = Environment.GetEnvironmentVariable("PEACH_SCRIPTED") == "1";
            var different = new List<string>();
            var count = 0;
            foreach (var directory in new[] { "dom", "html", "shadow-dom", "domparsing", "mathml", "FileAPI", "xhr", "url", "webmessaging", "css/selectors", "css/css-scoping" })
            {
                var path = Path.Combine(root, directory.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(path)) continue;

                foreach (var file in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)))
                {
                    var html = File.ReadAllText(file);
                    count++;
                    var oracle = Oracle(html);
                    var actual = ViaDom(html, scripted);
                    if (!string.Equals(oracle, actual, StringComparison.Ordinal))
                    {
                        different.Add(Path.GetRelativePath(root, file));
                        if (Environment.GetEnvironmentVariable("PEACH_DIFF_DIR") is { } dir)
                        {
                            File.WriteAllText(Path.Combine(dir, Path.GetFileName(file) + ".oracle.txt"), oracle);
                            File.WriteAllText(Path.Combine(dir, Path.GetFileName(file) + ".dom.txt"), actual);
                        }
                    }
                }
            }

            Assert.True(count > 0);
            if (scripted)
            {
                File.WriteAllLines(Path.Combine(Path.GetTempPath(), "scripted-differences.txt"), different);
                return;
            }

            Assert.True(different.Count == 0, $"{different.Count} of {count} differ, first: {string.Join(", ", different.Take(10))}");
        }
    }
}
