using System.Text;

namespace PeachBrackets.Benchmarks;

/// <summary>
/// A document of a given number of sections and a style sheet of a given number of rules, both made from a fixed seed so every run and every
/// variant sees the same input. The elements nest the way a real page does (sections of lists of items of links), repeat a small set of classes
/// and attributes (so rules can share), and the rules mix the selector shapes a real style sheet has: class, id, tag, attribute, descendant, child,
/// sibling, structural and functional pseudo-classes.
/// </summary>
internal static class StyleDocument
{
    private static readonly string[] Tags = ["div", "span", "p", "em", "b"];

    public static string Build(int sections, int rules)
    {
        var rng = new Random(20260129);
        var css = new StringBuilder();
        for (var i = 0; i < rules; i++) css.Append(Rule(rng, i)).Append('\n');

        var body = new StringBuilder();
        for (var s = 0; s < sections; s++)
        {
            body.Append("<section class=\"s").Append(s % 24).Append(s % 5 == 0 ? " wide" : "").Append("\">");
            body.Append("<h2 class=\"t").Append(s % 7).Append("\">Section ").Append(s).Append("</h2>");
            body.Append("<ul class=\"l").Append(s % 9).Append("\">");
            for (var i = 0; i < 8; i++)
            {
                var inline = Tags[(s + i) % Tags.Length];
                body.Append("<li class=\"i").Append(i % 6).Append('"');
                if (i % 4 == 0) body.Append(" data-k=\"").Append(i % 3).Append('"');
                body.Append("><a href=\"#").Append(i % 5).Append("\" class=\"a").Append(i % 4).Append("\">link</a> ");
                body.Append('<').Append(inline).Append(" class=\"c").Append((s + i) % 11).Append("\">text</").Append(inline).Append('>');
                if (s % 17 == 0 && i == 0) body.Append("<p id=\"p").Append(s).Append("\">unique</p>");
                body.Append("</li>");
            }

            body.Append("</ul></section>");
        }

        return $"<!DOCTYPE html><html><head><style>* {{ font-family: Bench; }} {css}</style></head><body>{body}</body></html>";
    }

    /// <summary>
    /// A document of a few kinds of element repeated many times, the way a report, an invoice or a list of products is: many rows, each of the same
    /// handful of cells, under a small style sheet of class and structural rules. Most elements are matched by exactly the rules that match many others.
    /// </summary>
    public static string BuildRepetitive(int rows, int rules)
    {
        var css = new StringBuilder();
        css.Append("* { font-family: Bench; } .row { display: block; margin-left: 2pt } .row:nth-child(even) { background-color: #eee } .row:first-child { font-weight: bold } ");
        for (var i = 0; i < rules; i++)
        {
            var cls = new[] { "name", "qty", "price", "note", "row" }[i % 5];
            css.Append('.').Append(cls).Append(i % 7).Append(" { color: #").Append((i * 2654435761u % 0x1000000).ToString("x6")).Append(" } ");
        }

        css.Append(".name { color: #123456 } .qty { margin-left: 3pt } .price { font-weight: bold } .note { font-style: italic } .row > span:first-child { padding: 1pt } ");

        var body = new StringBuilder();
        for (var i = 0; i < rows; i++)
        {
            body.Append("<div class=\"row r").Append(i % 3).Append("\"><span class=\"name\">item ").Append(i).Append("</span><span class=\"qty\">").Append(i % 9)
                .Append("</span><b class=\"price\">").Append(i % 50).Append("</b>");
            if (i % 4 == 0) body.Append("<i class=\"note\">note</i>");
            body.Append("</div>");
        }

        return $"<!DOCTYPE html><html><head><style>{css}</style></head><body>{body}</body></html>";
    }

    private static string Rule(Random rng, int index)
    {
        string Class(string prefix, int count) => "." + prefix + rng.Next(count);

        var selector = rng.Next(14) switch
        {
            0 => Class("s", 24) + " " + Class("i", 6),
            1 => Class("l", 9) + " > li" + Class("i", 6),
            2 => "li" + Class("i", 6) + " > a" + Class("a", 4),
            3 => Class("c", 11),
            4 => "section" + Class("s", 24) + " h2",
            5 => "li:nth-child(" + (2 + rng.Next(4)) + "n+" + rng.Next(3) + ") a",
            6 => "li[data-k=\"" + rng.Next(3) + "\"]",
            7 => "a[href=\"#" + rng.Next(5) + "\"]",
            8 => "h2" + Class("t", 7) + " + ul",
            9 => "li" + Class("i", 6) + " ~ li" + Class("i", 6),
            10 => "ul:not(" + Class("l", 9) + ") > li:first-child",
            11 => ":is(section, ul)" + Class("s", 24) + " li",
            12 => "#p" + (rng.Next(14) * 17),
            _ => Tags[rng.Next(Tags.Length)] + Class("c", 11),
        };

        var declaration = (index % 5) switch
        {
            0 => "color: #" + rng.Next(0x1000000).ToString("x6"),
            1 => "margin-left: " + rng.Next(8) + "pt",
            2 => "padding: " + rng.Next(6) + "pt",
            3 => "font-weight: " + (rng.Next(2) == 0 ? "bold" : "normal"),
            _ => "background-color: #" + rng.Next(0x1000000).ToString("x6"),
        };

        return selector + " { " + declaration + " }";
    }
}
