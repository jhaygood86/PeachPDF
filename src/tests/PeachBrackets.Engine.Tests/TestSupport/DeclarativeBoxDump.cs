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
    /// no font decides: what each box is, its text and the state it holds beside its style, and every property whose computed value is not the initial one (with a hash of
    /// all of them, so a property that is initial in one build and not in another cannot hide). <see cref="Geometry"/> is where layout put each box, which depends on the
    /// fonts of the machine; it is compared between two builds on the same machine, and with a recorded file only when the machine is the one the file was made on.
    /// </summary>
    internal static class DeclarativeBoxDump
    {
        private static readonly Dictionary<string, string?> Initial = CssUtils.SnapshotProperties(CssBox.CreateBlock());

        /// <summary>The style part of the dump of the tree under <paramref name="root"/>.</summary>
        /// <param name="root">the root box</param>
        /// <param name="comparable">whether the dump leaves out what the two descriptions of a declarative page legitimately say differently, so that the dump of the boxes
        /// the builders made can be compared with the dump of the boxes made from their DOM: the colors the cascade resolves from <c>currentcolor</c> after the cascade (the
        /// outline and the column rule) are left out when they are the box's own color, so is the <c>table-layout</c> of a box that is no table, and there is no hash line</param>
        public static string Style(CssBox root, bool comparable = false)
        {
            var text = new StringBuilder();
            var all = new StringBuilder();
            WalkStyle(root, 0, text, all, comparable);
            return comparable ? text.ToString() : "full-sha256: " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all.ToString())))[..32] + "\n" + text;
        }

        /// <summary>The geometry part of the dump of the tree under <paramref name="root"/>.</summary>
        public static string Geometry(CssBox root)
        {
            var text = new StringBuilder();
            WalkGeometry(root, 0, text);
            return text.ToString();
        }

        private static void WalkStyle(CssBox box, int depth, StringBuilder text, StringBuilder all, bool comparable)
        {
            // The content a slot is filled with is in a div of the page's DOM, where the builders' boxes had an anonymous box.
            var head = new StringBuilder().Append(' ', depth).Append(box.GetType().Name).Append(' ').Append(box.HtmlTag?.Name ?? (comparable && box.GetType() == typeof(CssBox) && box.Text is null ? "div" : "-"));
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

                if (comparable && name is "outline-color" or "column-rule-color" && value == snapshot.GetValueOrDefault("color"))
                    continue;

                // The table-layout of a table reaches every box below it (its style area is inherited whole), but only the boxes made after it was set: a leak of the
                // engine that depends on when a box inherits, and one that no box but a table reads.
                if (comparable && name == "table-layout" && box.Display.Value is not (DisplayMode.Table or DisplayMode.InlineTable))
                    continue;

                // The box a slot is filled with is marked as no structure element; the builders' anonymous box needed no mark.
                if (comparable && name == "-peachpdf-pdf-tag-type" && value == "none")
                    continue;

                // A marker takes its list style from its item when the page is loaded; the builders' marker took it when it was made, before the list set it on the item.
                if (comparable && box is CssBoxMarker && name.StartsWith("list-style", StringComparison.Ordinal))
                    continue;

                // The font a machine falls back to is its own, and is the initial font-family wherever it is.
                var isDefaultFont = name == PropertyNames.FontFamily && value == DefaultFontResolver.DefaultFont;
                var line = new StringBuilder().Append(' ', depth + 1).Append(name).Append(": ").Append(isDefaultFont ? "<default>" : value).Append('\n');
                all.Append(line);
                if (!isDefaultFont && (!Initial.TryGetValue(name, out var initial) || initial != value))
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
                WalkStyle(child, depth + 1, text, all, comparable);
        }

        private static void WalkGeometry(CssBox box, int depth, StringBuilder text)
        {
            text.Append(' ', depth).Append(box.GetType().Name).Append(' ').Append(box.HtmlTag?.Name ?? "-")
                .Append(" at=").Append(Number(box.Location.X)).Append(',').Append(Number(box.Location.Y))
                .Append(" to=").Append(Number(box.ActualRight)).Append(',').Append(Number(box.ActualBottom));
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
