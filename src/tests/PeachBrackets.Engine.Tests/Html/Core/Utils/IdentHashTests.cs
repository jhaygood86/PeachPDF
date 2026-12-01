using PeachBrackets.Html.Utils;

namespace PeachBrackets.Engine.Tests.Html.Core.Utils
{
    public class IdentHashTests
    {
        [Theory]
        [InlineData("div", "DIV")]
        [InlineData("Content-Box", "content-box")]
        [InlineData("straße", "STRASSE", false)] // not OrdinalIgnoreCase-equal: must be free to differ
        [InlineData("ÄÖÜ", "äöü")]
        public void Hash_IsEqualForNamesEqualUnderOrdinalIgnoreCase(string a, string b, bool equalNames = true)
        {
            Assert.Equal(equalNames, string.Equals(a, b, StringComparison.OrdinalIgnoreCase));
            if (equalNames) Assert.Equal(IdentHash.Of(a), IdentHash.Of(b));
        }

        [Fact]
        public void Hash_OfDifferentNames_Differs()
        {
            Assert.NotEqual(IdentHash.Of("div"), IdentHash.Of("span"));
            Assert.NotEqual(IdentHash.Of("a"), IdentHash.Of("b"));
        }

        [Fact]
        public void Hash_OfEmpty_IsZeroAndNeverProducedForAName()
        {
            Assert.Equal(0u, IdentHash.Of(""));
            Assert.NotEqual(0u, IdentHash.Of("x"));
        }

        [Fact]
        public void Salting_SeparatesTagClassAndId()
        {
            var h = IdentHash.Of("box");
            Assert.NotEqual(IdentHash.Salted(h, IdentHash.TagSalt), IdentHash.Salted(h, IdentHash.ClassSalt));
            Assert.NotEqual(IdentHash.Salted(h, IdentHash.IdSalt), IdentHash.Salted(h, IdentHash.ClassSalt));
            Assert.Equal(0u, IdentHash.Salted(0, IdentHash.TagSalt));
        }
    }
}
