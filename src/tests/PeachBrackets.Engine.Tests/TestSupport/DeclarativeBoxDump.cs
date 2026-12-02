using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Css;
using PeachBrackets.Html.Utils;

namespace PeachBrackets.Engine.Tests.TestSupport
{
    /// <summary>
    /// A text of a laid-out declarative page, one line per box, in two parts that are pinned differently. <see cref="Style"/> is what the builders and the cascade make and
    /// no font decides (not even the family a box names, which the machine's default font changes the reading of): what each box is, its text and the state it holds beside its style, and every property whose computed value is not the initial one (with a hash of
    /// all of them, so a property that is initial in one build and not in another cannot hide). <see cref="Geometry"/> is where layout put each box and the font family it was set in, which depend on the
    /// fonts of the machine; it is compared between two builds on the same machine, and with a recorded file only when the machine is the one the file was made on.
    /// </summary>
    internal static class DeclarativeBoxDump
    {
        private static readonly Dictionary<string, string?> Initial = CssUtils.SnapshotProperties(CssBox.CreateBlock());

        /// <summary>The style part of the dump of the tree under <paramref name="root"/>.</summary>
        /// <param name="root">the root box</param>
        public static string Style(CssBox root)
        {
            var text = new StringBuilder();
            var all = new StringBuilder();
            WalkStyle(root, 0, text, all);
            return "full-sha256: " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all.ToString())))[..32] + "\n" + text;
        }

        /// <summary>The geometry part of the dump of the tree under <paramref name="root"/>.</summary>
        public static string Geometry(CssBox root)
        {
            var text = new StringBuilder();
            WalkGeometry(root, 0, text);
            return text.ToString();
        }

        private static void WalkStyle(CssBox box, int depth, StringBuilder text, StringBuilder all)
        {
            var head = new StringBuilder().Append(' ', depth).Append(box.GetType().Name).Append(' ').Append(box.HtmlTag?.Name ?? "-");
            if (box.HtmlTag?.Attributes is { Count: > 0 } attributes)
            {
                // The style attribute is the builder's own record in the DOM, not something both builds have.
                foreach (var (name, value) in attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!name.Equals("style", StringComparison.OrdinalIgnoreCase))
                        head.Append(' ').Append(name).Append("=\"").Append(value).Append('"');
                }
            }

            if (box.Text is { } own)
                head.Append(" text=\"").Append(Escape(own)).Append('"');
            Append(head, " section-begin", box.SectionBeginId);
            Append(head, " section-end", box.SectionEndId);
            Append(head, " section-counter", box.SectionPageCounterSectionId);
            if (box.SectionPageCounterIsTotal) head.Append(" section-total");
            if (box.PendingAutoDirection) head.Append(" pending-auto-direction");
            if (box.IsDisplayContentsShell) head.Append(" display-contents-shell");

            text.Append(head).Append('\n');
            all.Append(head).Append('\n');

            var snapshot = CssUtils.SnapshotProperties(box);
            foreach (var (name, value) in snapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (value is null)
                    continue;

                // The family a box names is compared by the geometry part instead (see Geometry). Whether "Arial" is the family a builder wrote or the machine's own default
                // is decided by the machine (Segoe UI on Windows, a Liberation or DejaVu family on Linux, Arial on a Mac whose tests keep Arial as the default), so no
                // value of this property reads the same everywhere.
                if (name == PropertyNames.FontFamily)
                    continue;

                var line = new StringBuilder().Append(' ', depth + 1).Append(name).Append(": ").Append(value).Append('\n');
                all.Append(line);
                if (!Initial.TryGetValue(name, out var initial) || initial != value)
                    text.Append(line);
            }

            if (CssUtils.SnapshotCustomProperties(box) is { } custom)
            {
                foreach (var (name, value) in custom.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    var line = new StringBuilder().Append(' ', depth + 1).Append("--").Append(name).Append(": ").Append(value).Append('\n');
                    text.Append(line);
                    all.Append(line);
                }
            }

            foreach (var child in box.Boxes)
                WalkStyle(child, depth + 1, text, all);
        }

        private static void WalkGeometry(CssBox box, int depth, StringBuilder text)
        {
            text.Append(' ', depth).Append(box.GetType().Name).Append(' ').Append(box.HtmlTag?.Name ?? "-")
                .Append(" at=").Append(Number(box.Location.X)).Append(',').Append(Number(box.Location.Y))
                .Append(" to=").Append(Number(box.ActualRight)).Append(',').Append(Number(box.ActualBottom))
                .Append(" font=").Append(CssUtils.SnapshotProperties(box).GetValueOrDefault(PropertyNames.FontFamily));
            if (box.Text is not null)
                text.Append(" words=").Append(box.Words.Count);
            text.Append('\n');

            foreach (var child in box.Boxes)
                WalkGeometry(child, depth + 1, text);
        }

        private static void Append(StringBuilder head, string label, string? value)
        {
            if (value is not null)
                head.Append(label).Append("=\"").Append(value).Append('"');
        }

        private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static string Escape(string text) =>
            text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
