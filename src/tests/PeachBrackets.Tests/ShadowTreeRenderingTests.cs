using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// A declarative shadow tree is what is laid out and painted in place of its host's children, with the host's light children where its slots are: the page
/// looks as the same page written without a shadow tree does.
/// </summary>
public class ShadowTreeRenderingTests
{
    private static HtmlDocumentOptions Options() => new() { MediaType = MediaType.Screen, PageWidthPoints = 300 };

    private static async Task<byte[]> PaintAsync(string body, string head = "")
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(body, head), Options());
        using (document)
        {
            var page = document.Pages[0];
            using var canvas = context.CreateCanvas((int)Math.Ceiling(page.WidthPoints), (int)Math.Ceiling(page.HeightPoints));
            canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, page.WidthPoints, page.HeightPoints);
            await document.PaintPageAsync(0, canvas);
            return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
        }
    }

    private static async Task AssertSamePageAsync(string withShadow, string without, string shadowHead = "", string plainHead = "")
    {
        var shadow = await PaintAsync(withShadow, shadowHead);
        var plain = await PaintAsync(without, plainHead);
        Assert.Contains(shadow, b => b != 255); // something is drawn
        Assert.True(shadow.AsSpan().SequenceEqual(plain), "The shadow tree page does not paint as the page written without one.");
    }

    [Fact]
    public Task TheShadowTree_IsLaidOutInPlaceOfTheHostsChildren() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'>shadow</p></template>light</div>",
        "<div><p style='margin:0'>shadow</p></div>");

    [Fact]
    public Task TheDefaultSlot_TakesTheLightChildren() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'>A <slot></slot> B</p></template>light <b>bold</b></div>",
        "<div><p style='margin:0'>A light <b>bold</b> B</p></div>");

    [Fact]
    public Task ANamedSlot_TakesTheChildrenThatNameIt_AndTheDefaultSlotTheRest() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'><slot name=x></slot>|<slot></slot></p></template><i>rest</i><b slot=x>named</b></div>",
        "<div><p style='margin:0'><b>named</b>|<i>rest</i></p></div>");

    [Fact]
    public Task ASlotNothingIsAssignedTo_ShowsItsFallbackContent() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'><slot name=x>fallback</slot></p></template></div>",
        "<div><p style='margin:0'>fallback</p></div>");

    [Fact]
    public Task AnAssignedSlot_HidesItsFallbackContent() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'><slot>fallback</slot></p></template>given</div>",
        "<div><p style='margin:0'>given</p></div>");

    [Fact]
    public Task ALightChildNoSlotTakes_IsNotShown() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'>only this</p></template>not shown</div>",
        "<div><p style='margin:0'>only this</p></div>");

    [Fact]
    public Task AShadowTreeInsideAShadowTree_IsFlattenedToo() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><section><template shadowrootmode=closed><p style='margin:0'>inner <slot></slot></p></template><slot></slot></section></template>deep</div>",
        "<div><section><p style='margin:0'>inner deep</p></section></div>");

    [Fact]
    public Task ASlotIsDisplayContents_SoItsContentIsTheFlexItemsOfItsParent() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><div style='display:flex'><slot></slot></div></template><span style='width:60pt'>a</span><span>b</span></div>",
        "<div><div style='display:flex'><span style='width:60pt'>a</span><span>b</span></div></div>");

    [Fact]
    public Task AStyleElementInAShadowTree_StylesThatTree() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>p { color: rgb(255, 0, 0); margin: 0 }</style><p>x</p></template></div>",
        "<div><p style='color: rgb(255, 0, 0); margin: 0'>x</p></div>");

    [Fact]
    public Task AStyleElementInAShadowTree_DoesNotStyleTheDocument() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>p { color: rgb(255, 0, 0) }</style></template></div><p style='margin:0'>outside</p>",
        "<div></div><p style='margin:0'>outside</p>");

    [Fact]
    public Task TheDocumentsStyleSheets_DoNotReachIntoAShadowTree() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'>inside</p></template></div>",
        "<div><p style='margin:0'>inside</p></div>",
        shadowHead: "<style>p { color: rgb(255, 0, 0); font-size: 30pt } div p { font-weight: bold }</style>");

    [Fact]
    public Task InheritedProperties_CrossTheShadowBoundary() => AssertSamePageAsync(
        "<div style='color: rgb(255, 0, 0); font-size: 20pt'><template shadowrootmode=open><p style='margin:0'>inherits</p></template></div>",
        "<div style='color: rgb(255, 0, 0); font-size: 20pt'><p style='margin:0'>inherits</p></div>");

    [Fact]
    public Task ALightChildIsStyledByTheDocument_NotByTheShadowTreeItIsSlottedInto() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>span { color: rgb(0, 0, 255) }</style><p style='margin:0'><slot></slot></p></template><span>light</span></div>",
        "<div><p style='margin:0'><span style='color: rgb(255, 0, 0)'>light</span></p></div>",
        shadowHead: "<style>span { color: rgb(255, 0, 0) }</style>",
        plainHead: "");

    [Fact]
    public Task EachShadowTreeHasItsOwnStyleSheets() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>p { color: rgb(255, 0, 0); margin: 0 }</style><p>a</p></template></div>"
        + "<div><template shadowrootmode=open><style>p { color: rgb(0, 0, 255); margin: 0 }</style><p>b</p></template></div>",
        "<div><p style='color: rgb(255, 0, 0); margin: 0'>a</p></div><div><p style='color: rgb(0, 0, 255); margin: 0'>b</p></div>");

    [Fact]
    public Task AFontFaceInAShadowTreesSheet_IsTheDocuments() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>@keyframes k { from { opacity: 1 } to { opacity: 1 } } p { margin: 0 }</style><p>x</p></template></div>",
        "<div><p style='margin: 0'>x</p></div>");

    private const string Red = "color: rgb(255, 0, 0)";
    private const string Blue = "color: rgb(0, 0, 255)";

    [Fact]
    public Task Host_StylesTheShadowHost_FromTheShadowTreesSheet() => AssertSamePageAsync(
        $"<div><template shadowrootmode=open><style>:host {{ {Red}; font-size: 20pt }} p {{ margin: 0 }}</style><p>x</p></template></div>",
        $"<div style='{Red}; font-size: 20pt'><p style='margin:0'>x</p></div>");

    [Fact]
    public Task AHostRuleInTheDocument_MatchesNothing() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><p style='margin:0'>x</p></template></div>",
        "<div><p style='margin:0'>x</p></div>",
        shadowHead: $"<style>:host {{ {Red} }} :root, :host {{ --a: 1 }}</style>");

    [Fact]
    public async Task HostWithAnArgument_MatchesTheHostOnlyWhenTheArgumentDoes()
    {
        await AssertSamePageAsync(
            $"<div class=on><template shadowrootmode=open><style>:host(.on) {{ {Red} }} p {{ margin: 0 }}</style><p>x</p></template></div>",
            $"<div class=on style='{Red}'><p style='margin:0'>x</p></div>");
        await AssertSamePageAsync(
            $"<div class=off><template shadowrootmode=open><style>:host(.on) {{ {Red} }} p {{ margin: 0 }}</style><p>x</p></template></div>",
            "<div class=off><p style='margin:0'>x</p></div>");
    }

    [Fact]
    public Task TheOuterContextWins_ForNormalDeclarations() => AssertSamePageAsync(
        $"<div><template shadowrootmode=open><style>:host {{ {Red} }} p {{ margin: 0 }}</style><p>x</p></template></div>",
        $"<div style='{Blue}'><p style='margin:0'>x</p></div>",
        shadowHead: $"<style>div {{ {Blue} }}</style>");

    [Fact]
    public Task TheInnerContextWins_ForImportantDeclarations() => AssertSamePageAsync(
        $"<div><template shadowrootmode=open><style>:host {{ {Red} !important }} p {{ margin: 0 }}</style><p>x</p></template></div>",
        $"<div style='{Red}'><p style='margin:0'>x</p></div>",
        shadowHead: $"<style>div {{ {Blue} !important }}</style>");

    [Fact]
    public Task HostContext_MatchesWhenTheHostOrAnAncestorDoes() => AssertSamePageAsync(
        $"<section class=dark><div><template shadowrootmode=open><style>:host-context(.dark) {{ {Red} }} p {{ margin: 0 }}</style><p>x</p></template></div></section>",
        $"<section class=dark><div style='{Red}'><p style='margin:0'>x</p></div></section>");

    [Fact]
    public Task AChildSelectorFromTheHost_ReachesTheTreesTopLevelBoxes() => AssertSamePageAsync(
        $"<div><template shadowrootmode=open><style>:host > p {{ {Red}; margin: 0 }} :host p.deep {{ {Blue} }}</style><p>x</p><section><p class=deep>y</p></section></template></div>",
        $"<div><p style='{Red}; margin: 0'>x</p><section><p style='{Blue}'>y</p></section></div>");

    [Fact]
    public Task Slotted_StylesTheNodesAssignedToTheSlot_FromTheShadowTreesSheet() => AssertSamePageAsync(
        $"<div><template shadowrootmode=open><style>::slotted(span) {{ {Red} }} p {{ margin: 0 }}</style><p><slot></slot></p></template><span>s</span><b>b</b></div>",
        $"<div><p style='margin:0'><span style='{Red}'>s</span><b>b</b></p></div>");

    [Fact]
    public Task TheOuterContextWins_OverSlotted() => AssertSamePageAsync(
        $"<div><template shadowrootmode=open><style>::slotted(span) {{ {Red} }} p {{ margin: 0 }}</style><p><slot></slot></p></template><span>s</span></div>",
        $"<div><p style='margin:0'><span style='{Blue}'>s</span></p></div>",
        shadowHead: $"<style>span {{ {Blue} }}</style>");

    [Fact]
    public Task Part_StylesAnElementOfAShadowTree_FromTheTreeTheHostIsIn() => AssertSamePageAsync(
        "<x-el><template shadowrootmode=open><style>p { margin: 0 }</style><p part='label big'>x</p><p part=other>y</p></template></x-el>",
        $"<x-el><p style='margin:0; {Red}'>x</p><p style='margin:0'>y</p></x-el>",
        shadowHead: $"<style>x-el::part(label) {{ {Red} }}</style>");

    [Fact]
    public Task Part_WithSeveralNames_NeedsAllOfThem() => AssertSamePageAsync(
        "<x-el><template shadowrootmode=open><style>p { margin: 0 }</style><p part=a>x</p><p part='a b'>y</p></template></x-el>",
        $"<x-el><p style='margin:0'>x</p><p style='margin:0; {Red}'>y</p></x-el>",
        shadowHead: $"<style>x-el::part(a b) {{ {Red} }}</style>");

    [Fact]
    public Task ExportParts_PassesAPartOnToTheTreeOutsideTheHost() => AssertSamePageAsync(
        "<x-outer><template shadowrootmode=open><x-inner exportparts='label: renamed'><template shadowrootmode=open><style>p { margin: 0 }</style><p part=label>x</p></template></x-inner></template></x-outer>",
        $"<x-outer><x-inner><p style='margin:0; {Red}'>x</p></x-inner></x-outer>",
        shadowHead: $"<style>x-outer::part(renamed) {{ {Red} }}</style>");
}
