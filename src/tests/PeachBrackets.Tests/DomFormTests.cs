using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The form owner of a control and the controls of a form as the public DOM has them.</summary>
public class DomFormTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void AControl_IsOwnedByTheFormAboveIt_OrTheOneItsFormAttributeNames()
    {
        var document = Parse("<form id=a><input id=in><div><button id=b></button></div></form><form id=c></form><input id=out form=c><input id=gone form=nope><div id=d></div>");

        Assert.Same(document.GetElementById("a"), document.GetElementById("in")!.Form);
        Assert.Same(document.GetElementById("a"), document.GetElementById("b")!.Form);
        Assert.Same(document.GetElementById("c"), document.GetElementById("out")!.Form);
        Assert.Null(document.GetElementById("gone")!.Form);
        Assert.Null(document.GetElementById("d")!.Form);
        Assert.False(document.GetElementById("d")!.IsFormListed);
        Assert.True(document.GetElementById("in")!.IsFormListed);
    }

    [Fact]
    public void TheFormAttributeNamingAnElementThatIsNotAForm_MeansNoOwner_EvenInsideAForm()
    {
        var document = Parse("<form><input id=x form=notform></form><div id=notform></div>");

        Assert.Null(document.GetElementById("x")!.Form);
    }

    [Fact]
    public void FormElements_ListsTheOwnedControlsInTreeOrder_WithoutImageInputs_AndIncludingOnesOutsideItWithTheAttribute()
    {
        var document = Parse("<form id=a><input id=1><input id=2 type=image><select id=3></select></form><textarea id=4 form=a></textarea><form id=other><input id=5></form>");
        var form = document.GetElementById("a")!;

        Assert.Equal(["1", "3", "4"], form.FormElements.Select(each => each.Id));
        Assert.Empty(document.GetElementById("1")!.FormElements);
    }

    [Fact]
    public void AFormInAShadowTree_OwnsTheControlsOfThatTree()
    {
        var document = Parse("<div id=h></div><input id=outside>");
        var root = document.GetElementById("h")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.InnerHtml = "<form id=f><input id=in></form>";
        var form = root.GetElementById("f")!;

        Assert.Equal(["in"], form.FormElements.Select(each => each.Id));
        Assert.Same(form, root.GetElementById("in")!.Form);
    }
}
