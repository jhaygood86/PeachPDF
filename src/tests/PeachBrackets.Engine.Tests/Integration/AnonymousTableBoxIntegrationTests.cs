using PeachPDF.Rendering;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachBrackets.Css;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using PeachDrawing.PDF.Engine.Drawing;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Coverage for CSS2.1 §17.2.1 anonymous table-object generation (<c>DomParser.CorrectAnonymousTablesGenerateMissingChildWrappers</c>)
    /// against exactly the shape the real Acid2 test's table line exercises: a `display:table` parent
    /// whose non-row children have mixed display values (already `table-cell`, a nested `display:table`,
    /// and a default block/list-item), which must all land in a single synthesized anonymous
    /// `table-row`, with only the non-cell children individually cell-wrapped. This combination had no
    /// prior coverage - two real bugs survived here: rules 2.1/2.2 only wrapped the single box being
    /// visited instead of grouping the whole consecutive run of non-proper-table-child siblings (so
    /// four rows were created instead of one), and rule 2.3's sibling-grouping predicate was inverted.
    /// </summary>
    public class AnonymousTableBoxIntegrationTests
    {
        private const string Columns = "<col style='width:50%'><col style='width:30%'><col style='width:20%'>";
        private const string Cells = "<td>A</td><td>B</td><td>C</td>";
        private const string LastRow = "<tr><td>d</td><td>e</td><td>f</td></tr>";

        /// <summary>
        /// The white space after the start tag of a table, column group, row group or row is removed (CSS 2.1 §17.2.1) whatever rule matches the
        /// pseudo-elements of those elements: one that generates no box is not a sibling the space could stand beside. It was kept, and became an
        /// extra cell or row (issue #2645).
        /// </summary>
        [Theory]
        [MemberData(nameof(RulesAndTables))]
        public async Task WhitespaceAtTheStartOfATablePart_MakesNoCellOrRow_WhateverMatchesItsPseudoElements(string rule, string table)
        {
            var expected = await CellPositions("", table.Replace("\n", ""));

            Assert.Equal(6, expected.Count);
            Assert.Equal(expected, await CellPositions(rule, table));
        }

        /// <summary>
        /// A comment splits the white space around it into two text boxes, and an element that is not displayed stands between two without a box of its own.
        /// Each text box was kept for the other, and became an extra cell or row (issue #2651); the element itself did too.
        /// </summary>
        [Theory]
        [MemberData(nameof(ThingsWithoutABoxInTables))]
        public async Task WhatHasNoBoxBetweenTableParts_MakesNoCellOrRow(string thing, string table)
        {
            var expected = await CellPositions("", table.Replace("@", ""));

            Assert.NotEmpty(expected);
            Assert.Equal(expected, await CellPositions("", table.Replace("@", thing)));
        }

        public static TheoryData<string, string> ThingsWithoutABoxInTables()
        {
            // '@' is where the comment or element goes. The parser takes only a comment or a <template> in a column group.
            const string inColumns = $"<table>\n@\n<colgroup>\n@\n{Columns}\n@\n</colgroup>\n@\n<tr>{Cells}</tr>{LastRow}</table>";
            string[] anywhere =
            [
                $"<table><tr>\n@\n{Cells}</tr>{LastRow}</table>",
                $"<table><tr><td>A</td>\n@\n<td>B</td>\n@\n<td>C</td>\n@\n</tr>{LastRow}</table>",
                $"<table><tr>@<td>A</td>@<td>B</td>@<td>C</td>@</tr>{LastRow}</table>",
                $"<table>\n@\n<tr>{Cells}</tr>\n@\n{LastRow}\n@\n</table>",
                $"<table>\n@\n<thead>\n@\n<tr>\n@\n{Cells}\n@\n</tr>\n@\n</thead>\n@\n<tbody>\n@\n{LastRow}\n@\n</tbody>\n@\n<tfoot>@<tr><td>x</td></tr>@</tfoot></table>",
                $"<table>\n@\n<caption>cap</caption>\n@\n<tr>{Cells}</tr></table>",
                $"<table><tr>@<td rowspan='2'>A</td>@<td>B</td>@</tr><tr>@<td>C</td>@</tr>{LastRow}</table>",
                $"<table style='border-collapse:collapse'><tr>@<td>A</td>@<td>B</td>@</tr>{LastRow}</table>",
            ];
            // Cells with no row or table of their own, which get one anonymous row between them.
            const string cellsAlone = "<div>\n@\n<span style='display:table-cell'>A</span>\n@\n<span style='display:table-cell'>B</span>\n@\n</div>";

            var data = new TheoryData<string, string>();
            foreach (var thing in new[] { "<!-- c -->", "<!-- c -->\n<!-- d -->", "<template><td>t</td></template>", "<script>1</script>" })
            {
                foreach (var table in anywhere) data.Add(thing, table);
                data.Add(thing, cellsAlone);
                if (!thing.StartsWith("<script")) data.Add(thing, inColumns);
            }

            foreach (var table in anywhere[..3]) data.Add("<td hidden>h</td>", table);
            data.Add("<tr hidden><td>h</td><td>i</td><td>j</td><td>k</td></tr>", anywhere[3]);
            data.Add("<tr hidden><td>h</td></tr>", $"<table><thead>@<tr>{Cells}</tr>@</thead><tfoot>@<tr><td>x</td></tr>@</tfoot><tbody>@{LastRow}@</tbody></table>");

            return data;
        }

        [Fact]
        public async Task AColumnGroupWithoutColumns_SpansItsOwnCount_WhateverElseIsInIt()
        {
            const string table = "<table style='width:auto'><colgroup span='2' style='width:60pt'>@</colgroup><tr><td>A</td><td>B</td></tr></table>";

            Assert.Equal(await CellPositions("", table.Replace("@", "")), await CellPositions("", table.Replace("@", "\n<template></template>\n")));
        }

        /// <summary>A row with nothing in it to show is where it is in the table, so the table's height and the group around it are not measured from the page's corner.</summary>
        [Theory]
        [InlineData("<tr id='m'></tr>")]
        [InlineData("<tr id='m'>\n</tr>")]
        [InlineData("<tr id='m'><td hidden>h</td></tr>")]
        [InlineData("<tr id='m'>\n<td hidden>h</td>\n<td hidden>h</td>\n</tr>")]
        public async Task ARowWithoutCells_IsPlacedInTheTable(string empty)
        {
            const string row = "<tr><td>c</td></tr>";
            foreach (var mode in new[] { "horizontal-tb", "vertical-rl", "vertical-lr" })
            foreach (var rows in new[] { empty + row, row + empty, row + empty + row })
            {
                var (root, _) = await BuildAndLayout("<!DOCTYPE html><html><head><style>table{border-spacing:6pt}td{height:20pt;padding:0}p{height:30pt;margin:0}</style></head><body><p></p>"
                    + $"<table id='t' style='writing-mode:{mode};block-size:200pt'><tbody id='g'>{rows}</tbody></table></body></html>");
                CssBox table = LayoutHarness.FindById(root, "t")!, group = LayoutHarness.FindById(root, "g")!, line = LayoutHarness.FindById(root, "m")!;

                if (mode == "horizontal-tb") Assert.Equal(200, table.ActualBottom - table.Location.Y, 1);
                foreach (var part in new[] { group, line })
                {
                    Assert.InRange(part.Location.X, table.Location.X, table.ActualRight);
                    Assert.InRange(part.Location.Y, table.Location.Y, table.ActualBottom);
                    Assert.InRange(part.ActualRight, part.Location.X, table.ActualRight);
                    Assert.InRange(part.ActualBottom, part.Location.Y, table.ActualBottom);
                }
            }
        }

        /// <summary>
        /// A negative top margin takes an atomic inline out of its line's height but not below the height of an empty line (CSS 2.1 §10.8.1), so a comment
        /// beside it changes nothing. The expected offsets are Chrome's.
        /// </summary>
        [Theory]
        [InlineData("-200px", "0", 0)]
        [InlineData("-5px", "0", 0)]
        [InlineData("-200px", "50px", -50)]
        [InlineData("-20px", "50px", -20)]
        [InlineData("20px", "0", 20)]
        public async Task ANegativeTopMarginOnALoneAtomicInline_KeepsTheLinesStrut(string margin, string padding, double expected)
        {
            foreach (var display in new[] { "inline-flex", "inline-grid", "inline-block" })
            foreach (var around in new[] { "", "\n", "\n<!-- c -->\n" })
            {
                var (root, _) = await BuildAndLayout("<!DOCTYPE html><html><head><style>body{margin:0;font:12pt/20px Arial}p{height:300px;margin:0}</style></head><body><p></p>"
                    + $"<div id='line'>{around}<div id='box' style='display:{display};margin-top:{margin};padding-top:{padding}'><div>S</div></div>{around}</div></body></html>");

                Assert.Equal(expected, (LayoutHarness.FindById(root, "box")!.Location.Y - LayoutHarness.FindById(root, "line")!.Location.Y) / 0.75, 1);
            }
        }

        /// <summary>A hidden form control has a word of its own, which vertical text gave the room of a visible one, in a cell or anywhere else.</summary>
        [Theory]
        [InlineData("<div style='writing-mode:vertical-rl'><span id='a'>a</span>@<span id='b'>b</span></div>")]
        [InlineData("<table style='writing-mode:vertical-rl'><tr><td id='a'>a@</td>@<td id='b'>b</td></tr></table>")]
        public async Task AHiddenControl_TakesNoRoomInVerticalText(string body)
        {
            Assert.Equal(await Positions(""), await Positions("<input type='hidden' name='x'>"));

            async Task<string> Positions(string control)
            {
                var (root, _) = await BuildAndLayout("<!DOCTYPE html><html><body>" + body.Replace("@", control) + "</body></html>");
                return string.Join(" ", new[] { "a", "b" }.Select(id => LayoutHarness.FindById(root, id)!)
                    .Select(b => $"{b.ActualBottom:0.##} {string.Join(",", LayoutHarness.Descendants(b).Where(x => x.HtmlTag?.Name is not "input").SelectMany(x => x.Words).Select(w => $"{w.Left:0.##}/{w.Top:0.##}"))}"));
            }
        }

        /// <summary>A group with no row to show takes no border-spacing, with line breaks around what is hidden in it too.</summary>
        [Theory]
        [InlineData("<tbody>@</tbody>")]
        [InlineData("<thead>@</thead>")]
        [InlineData("<tfoot>@</tfoot>")]
        public async Task AGroupWithNothingToShow_TakesNoSpace(string group)
        {
            var expected = await CellPositions("", $"<table>{group.Replace("@", "")}<tr>{Cells}</tr>{LastRow}</table>");

            foreach (var content in new[] { "\n", "\n<!-- c -->\n", "\n<tr hidden><td>h</td></tr>\n", "<template></template>" })
                Assert.Equal(expected, await CellPositions("", $"<table>{group.Replace("@", content)}<tr>{Cells}</tr>{LastRow}</table>"));
        }

        /// <summary>A group with no row is in the table, where a link to it goes, and not at the page's corner.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("\n")]
        [InlineData("\n<tr hidden><td>h</td></tr>\n")]
        public async Task AGroupWithNothingToShow_IsPlacedInTheTable(string content)
        {
            const string row = "<tr><td>c</td></tr>";
            foreach (var mode in new[] { "horizontal-tb", "vertical-lr" })
            {
                var (root, _) = await BuildAndLayout($"<!DOCTYPE html><html><body><p>x</p><table style='writing-mode:{mode}'><tbody id='first'>{content}</tbody><tbody id='a'>{row}</tbody>"
                    + $"<tbody id='mid'>{content}</tbody><tbody id='b'>{row}</tbody><tbody id='last'>{content}</tbody></table></body></html>");
                CssBox a = Part("a"), b = Part("b");

                Assert.Equal(a.Location, Part("first").Location);
                Assert.Equal(mode == "horizontal-tb" ? new(a.Location.X, a.ActualBottom) : new(a.ActualRight, a.Location.Y), Part("mid").Location);
                Assert.Equal(mode == "horizontal-tb" ? new(b.Location.X, b.ActualBottom) : new(b.ActualRight, b.Location.Y), Part("last").Location);
                Assert.Equal(Part("mid").Location, new(Part("mid").ActualRight, Part("mid").ActualBottom));

                CssBox Part(string id) => LayoutHarness.FindById(root, id)!;
            }
        }

        /// <summary>A row without cells has no height and takes one border-spacing, as in Chrome. The row after an empty first one was at the top of the page.</summary>
        [Theory]
        [InlineData("<tr></tr>")]
        [InlineData("<tr><td hidden>h</td></tr>")]
        [InlineData("<tr><!-- c --></tr>")]
        [InlineData("<tr>\n<!-- c -->\n</tr>")]
        [InlineData("<tr>\n<td hidden>h</td>\n</tr>")]
        public async Task ARowWithoutCells_TakesOneBorderSpacing(string empty)
        {
            const string rule = "table{width:auto;border-spacing:6pt}td{height:20pt;padding:0;border:0}p{height:30pt;margin:0}";

            Assert.Equal(await Tops("", ""), await Tops("", empty, 6));
            Assert.Equal(await Tops("", ""), await Tops(empty, "", 6));
            Assert.Equal(await Tops("", ""), await Tops("<thead>" + empty + "</thead>", "", 6));

            // The tops of both cells, less what an empty row before them is expected to add.
            async Task<List<double>> Tops(string first, string between, double added = 0)
            {
                var (root, _) = await BuildAndLayout(
                    $"<!DOCTYPE html><html><head><style>{rule}</style></head><body><p></p><table>{first}<tr><td id='a'>a</td></tr>{between}<tr><td id='b'>b</td></tr></table></body></html>");

                return [Top("a") - (first.Length > 0 ? added : 0), Top("b") - added];

                double Top(string id) => Math.Round(LayoutHarness.FindById(root, id)!.Location.Y, 2);
            }
        }

        private static async Task<List<string>> CellPositions(string rule, string table)
        {
            var (root, _) = await BuildAndLayout(
                $"<!DOCTYPE html><html><head><style>table{{width:400pt}}td{{border:1px solid}}{rule}</style></head><body>{table}</body></html>");
            List<string> found = [];
            Collect(root);
            return found;

            void Collect(CssBox box)
            {
                foreach (var word in box.Words)
                    if (!string.IsNullOrWhiteSpace(word.Text)) found.Add(FormattableString.Invariant($"{word.Text}@{word.Left:0.##},{word.Top:0.##}"));
                foreach (var child in box.Boxes) Collect(child);
            }
        }

        public static TheoryData<string, string> RulesAndTables()
        {
            string[] rules =
            [
                "*, *::before, *::after { box-sizing: border-box }", "*::before { color: red }", "*::before { content: none }",
                "*::before { display: none }", "*::marker { color: red }", "*::before, *::after, *::marker { color: red }",
            ];
            string[] tables =
            [
                $"<table>\n<tr>{Cells}</tr>{LastRow}</table>",
                $"<table><colgroup>\n{Columns}</colgroup><tr>{Cells}</tr>{LastRow}</table>",
                $"<table><tbody>\n<tr>{Cells}</tr>{LastRow}</tbody></table>",
                $"<table><tr>\n{Cells}</tr>{LastRow}</table>",
                $"<table>\n<colgroup>\n{Columns}\n</colgroup>\n<tbody>\n<tr>\n{Cells}\n</tr>\n{LastRow}\n</tbody>\n</table>",
            ];

            var data = new TheoryData<string, string>();
            foreach (var rule in rules)
                foreach (var table in tables) data.Add(rule, table);

            return data;
        }

        [Fact]
        public async Task MixedNonRowChildren_AllGroupIntoOneAnonymousRow_WithOnlyNonCellsWrapped()
        {
            var html = """
                <!DOCTYPE html><html><head></head><body>
                <ul style="display:table">
                  <li class="first" style="display:table-cell"></li>
                  <li class="second" style="display:table"></li>
                  <li class="third" style="display:table-cell"></li>
                  <li class="fourth"></li>
                </ul>
                </body></html>
                """;

            var (root, _) = await BuildAndLayout(html);

            var ul = FindByTag(root, "ul")!;
            Assert.Single(ul.Boxes);

            var row = ul.Boxes[0];
            Assert.Equal(DisplayMode.TableRow, row.Display.Value);
            Assert.Equal(4, row.Boxes.Count);

            var first = FindByClass(root, "first")!;
            var second = FindByClass(root, "second")!;
            var third = FindByClass(root, "third")!;
            var fourth = FindByClass(root, "fourth")!;

            // Already-cell children stay direct children of the row (not re-wrapped).
            Assert.Same(row, first.ParentBox);
            Assert.Same(row, third.ParentBox);

            // Non-cell children each get their own anonymous table-cell wrapper as a direct row child.
            Assert.NotSame(row, second.ParentBox);
            Assert.Equal(DisplayMode.TableCell, second.ParentBox!.Display.Value);
            Assert.Same(row, second.ParentBox!.ParentBox);
            Assert.Single(second.ParentBox!.Boxes);

            Assert.NotSame(row, fourth.ParentBox);
            Assert.Equal(DisplayMode.TableCell, fourth.ParentBox!.Display.Value);
            Assert.Same(row, fourth.ParentBox!.ParentBox);
            Assert.Single(fourth.ParentBox!.Boxes);

            // The nested display:table on "second" establishes its own table, unaffected by the
            // anonymous-cell wrapper around it.
            Assert.Equal(DisplayMode.Table, second.Display.Value);

            // Row order must match document order.
            Assert.Equal(
                new[] { first, second.ParentBox, third, fourth.ParentBox },
                row.Boxes);
        }

        [Fact]
        public async Task RowGroupWithNonRowChildren_GroupsConsecutiveSiblingsIntoOneAnonymousRow()
        {
            // Rule 2.2: a row-group box's non-`table-row` children must group into one anonymous
            // `table-row`, stopping at the first already-`table-row` sibling - the same
            // consecutive-sibling-grouping shape as rule 2.1, but for a row-group parent instead of a
            // table parent (had no coverage; only rule 2.1/2.3's identically-shaped fix was tested).
            var html = """
                <!DOCTYPE html><html><head></head><body>
                <div style="display:table">
                  <div class="rowgroup" style="display:table-row-group">
                    <span class="a"></span>
                    <span class="b"></span>
                    <div class="realrow" style="display:table-row"></div>
                  </div>
                </div>
                </body></html>
                """;

            var root = await BuildOnly(html);

            var rowGroup = FindByClass(root, "rowgroup")!;
            Assert.Equal(2, rowGroup.Boxes.Count);

            // The anonymous row rule 2.2 wraps "a"/"b" in immediately cascades into rule 2.3 as well
            // (the new row's own children, "a"/"b", still aren't table-cells) - so the row ends up with
            // a single anonymous table-cell child wrapping both (via a further anonymous block box, the
            // usual inline-content-needs-a-block-wrapper mechanism, unrelated to the table rules under
            // test here), not "a"/"b" as its direct children.
            var anonRow = rowGroup.Boxes[0];
            Assert.Equal(DisplayMode.TableRow, anonRow.Display.Value);
            Assert.Single(anonRow.Boxes);

            var anonCell = anonRow.Boxes[0];
            Assert.Equal(DisplayMode.TableCell, anonCell.Display.Value);

            var a = FindByClass(root, "a")!;
            var b = FindByClass(root, "b")!;
            var realRow = FindByClass(root, "realrow")!;

            Assert.Same(anonCell, a.ParentBox!.ParentBox);
            Assert.Same(anonCell, b.ParentBox!.ParentBox);

            // Document order preserved: the anonymous row takes "a"'s original position, ahead of the
            // real table-row that follows it.
            Assert.Same(rowGroup, realRow.ParentBox);
            Assert.Equal(new[] { anonRow, realRow }, rowGroup.Boxes);
        }

        [Fact]
        public async Task MisparentedTableCell_WrappedInAnonymousRowThenTable_AtItsOriginalDocumentPosition()
        {
            // Two rules fire in sequence (CorrectAnonymousTablesGenerateMissingParents):
            //   3.1 — a `table-cell` whose parent isn't a `table-row` is wrapped in an anonymous
            //         `table-row` (both cells group into one, at cell1's original index);
            //   3.2 — that anonymous `table-row`, now a proper table child under a non-table parent
            //         (the body), is itself misparented and must be wrapped in an anonymous `table`.
            // Both wrappers are positioned via SetBeforeBox at the run's original index among its
            // siblings - not appended at the end, which would silently reorder it after later,
            // unrelated siblings. No `display:table` ancestor here deliberately - rule 3.1 fires purely
            // off "table-cell whose parent isn't table-row", regardless of any table context.
            var html = """
                <!DOCTYPE html><html><head></head><body>
                  <div class="before"></div>
                  <span class="cell1" style="display:table-cell"></span>
                  <span class="cell2" style="display:table-cell"></span>
                  <div class="after"></div>
                </body></html>
                """;

            var root = await BuildOnly(html);

            var body = FindByTag(root, "body")!;
            var before = FindByClass(root, "before")!;
            var after = FindByClass(root, "after")!;
            var cell1 = FindByClass(root, "cell1")!;
            var cell2 = FindByClass(root, "cell2")!;

            // 3.1: both cells share one anonymous table-row.
            var anonRow = cell1.ParentBox!;
            Assert.Equal(DisplayMode.TableRow, anonRow.Display.Value);
            Assert.Same(anonRow, cell2.ParentBox);

            // 3.2: the anonymous row is wrapped in an anonymous table (the table formatting context the
            // stray cells require per CSS2.1 §17.2.1) — without it the row would render outside any table.
            var anonTable = anonRow.ParentBox!;
            Assert.Null(anonTable.HtmlTag);
            Assert.Equal(DisplayMode.Table, anonTable.Display.Value);

            // The synthesized table must sit between "before" and "after" in document order, not after
            // "after" (which is what a naive append-at-the-end would produce).
            Assert.Equal(new[] { before, anonTable, after }, body.Boxes);
        }

        [Fact]
        public async Task MisparentedRowFollowedByRealRowGroup_JoinsTheSameAnonymousTable()
        {
            // CSS2.1 §17.2.1 rule 3.1 wraps the stray cell in an anonymous table-row; rule 3.2 then
            // must see that row and the following, already-proper, row group as *consecutive proper
            // table children* and wrap both into one anonymous table. Running 3.1 and 3.2 interleaved,
            // per child, evaluated 3.2 on the cell before 3.1 had wrapped it into a row - so the row
            // group (whose own turn came later in the same single pass) built its own, separate,
            // anonymous table instead of joining the first one.
            var html = """
                <!DOCTYPE html><html><head></head><body>
                  <span class="cell" style="display:table-cell"></span>
                  <div class="group" style="display:table-row-group">
                    <div class="row" style="display:table-row"></div>
                  </div>
                </body></html>
                """;

            var root = await BuildOnly(html);

            var body = FindByTag(root, "body")!;
            var cell = FindByClass(root, "cell")!;
            var group = FindByClass(root, "group")!;

            var anonRow = cell.ParentBox!;
            Assert.Equal(DisplayMode.TableRow, anonRow.Display.Value);

            var anonTable = anonRow.ParentBox!;
            Assert.Equal(DisplayMode.Table, anonTable.Display.Value);

            // The row group must be a child of the very same anonymous table as the anonymous row,
            // not of a second, separately-synthesized one.
            Assert.Same(anonTable, group.ParentBox);
            Assert.Single(body.Boxes);
            Assert.Equal(new[] { anonRow, group }, anonTable.Boxes);
        }

        [Fact]
        public async Task AnonymousTableStructureBoxes_InheritStyleFromTheirParent()
        {
            // CSS2.1 §6.2: every box, anonymous ones included, inherits the inheritable properties of
            // its parent rather than keeping the initial values - a bare `new CssBox(parent, null)`
            // (as opposed to `CssBox.CreateBox`) left the anonymous row/cell/table at the CSS initial
            // values instead, e.g. painting in the UA default color/font regardless of what the
            // misparented content around it actually specified.
            var html = """
                <!DOCTYPE html><html><head></head><body>
                  <div style="color: rgb(1, 2, 3); font-size: 20pt">
                    <span class="cell" style="display:table-cell"></span>
                  </div>
                </body></html>
                """;

            var root = await BuildOnly(html);
            var cell = FindByClass(root, "cell")!;

            var anonRow = cell.ParentBox!;
            Assert.Equal(DisplayMode.TableRow, anonRow.Display.Value);
            Assert.Equal("rgb(1, 2, 3)", anonRow.Color);

            var anonTable = anonRow.ParentBox!;
            Assert.Equal(DisplayMode.Table, anonTable.Display.Value);
            Assert.Equal("rgb(1, 2, 3)", anonTable.Color);
            Assert.Equal(20.0, anonTable.ActualFont.Size, 3);
        }

        [Fact]
        public async Task WhitespaceBetweenTwoMisparentedCells_IsRemoved_ButWhitespaceNextToOrdinaryInlineContentSurvives()
        {
            // CSS2.1 §17.2.1 rule 1.4: a whitespace-only anonymous inline box is only removed when
            // *both* its immediate siblings are internal table boxes (or 'table-caption') - the
            // pre-existing heuristic instead kept whitespace only when both neighbors were "IsInline",
            // which is false for an unwrapped 'table-cell' span, so it wrongly dropped the space
            // between ordinary text and a misparented cell that is about to become its own anonymous
            // table sibling, while still (by the same wrong test, coincidentally) removing the space
            // rule 1.4 actually requires removed, between the two cells. "wrap" is a block (not
            // inline) parent, so CSS2.1 §9.2.1.1 wraps the ordinary inline runs either side of the
            // resulting block-level anonymous table in their own anonymous block boxes - the kept
            // whitespace rides along as the last/first child of those wrappers, rather than staying a
            // direct child of "wrap" itself.
            var html = """
                <!DOCTYPE html><html><head></head><body>
                  <div class="wrap">
                    <span class="a">a</span>
                    <span class="b" style="display:table-cell">b</span>
                    <span class="c" style="display:table-cell">c</span>
                    <span class="d">d</span>
                  </div>
                </body></html>
                """;

            var root = await BuildOnly(html);

            var wrap = FindByClass(root, "wrap")!;
            var a = FindByClass(root, "a")!;
            var d = FindByClass(root, "d")!;

            // "a" is followed by a real whitespace-only text box, a sibling within its own anonymous
            // block wrapper - it must survive, not be stripped, since "a" isn't an internal table box.
            var aBlock = a.ParentBox!;
            var afterA = aBlock.Boxes[aBlock.Boxes.IndexOf(a) + 1];
            Assert.True(string.IsNullOrWhiteSpace(afterA.Text));

            // Likewise before "d", in its own anonymous block wrapper.
            var dBlock = d.ParentBox!;
            var beforeD = dBlock.Boxes[dBlock.Boxes.IndexOf(d) - 1];
            Assert.True(string.IsNullOrWhiteSpace(beforeD.Text));

            // The anonymous table wrapping "b"/"c" (between the two anonymous block wrappers) has
            // exactly two cells as its row's children - no stray whitespace-only cell in between them
            // (rule 1.4 removed that whitespace box before rule 2.3 could wrap it into one of its own).
            var anonTable = wrap.Boxes[wrap.Boxes.IndexOf(aBlock) + 1];
            Assert.Equal(DisplayMode.Table, anonTable.Display.Value);
            var row = anonTable.Boxes[0];
            Assert.Equal(2, row.Boxes.Count);
        }

        // ─── Helpers ─────────────────────────────────────────────────────────────

        // The anonymous-table-box correction pass (DomParser.CorrectAnonymousTables) runs during
        // SetHtml, before layout - these two tests only assert on the resulting box tree shape, so
        // building without a full PerformLayout avoids exercising the (separate, unrelated) table
        // layout engine against synthetic structures it wasn't otherwise being exercised against.
        private static async Task<CssBox> BuildOnly(string html)
        {
            var renderContext = new HtmlRenderContext();
            renderContext.PixelsPerPoint = 1.0;
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            Assert.NotNull(container.Root);
            return container.Root!;
        }

        private static async Task<(CssBox root, HtmlContainerInt container)> BuildAndLayout(string html)
        {
            var renderContext = new HtmlRenderContext();
            renderContext.PixelsPerPoint = 1.0;
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            Assert.NotNull(container.Root);
            return (container.Root!, container);
        }

        private static CssBox? FindByTag(CssBox box, string tag)
        {
            if (box.HtmlTag?.Name.Equals(tag, System.StringComparison.OrdinalIgnoreCase) == true)
                return box;
            foreach (var child in box.Boxes)
            {
                var found = FindByTag(child, tag);
                if (found != null) return found;
            }
            return null;
        }

        private static CssBox? FindByClass(CssBox box, string className)
        {
            var val = box.HtmlTag?.TryGetAttribute("class", "");
            if (val != null && val.Split(' ').Contains(className))
                return box;
            foreach (var child in box.Boxes)
            {
                var found = FindByClass(child, className);
                if (found != null) return found;
            }
            return null;
        }
    }
}
