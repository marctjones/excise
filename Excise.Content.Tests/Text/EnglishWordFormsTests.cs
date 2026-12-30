using AwesomeAssertions;
using Excise.Content.Text;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>
/// #2067: the stemmer and the irregular table behind the word-forms match. Each pair is
/// checked both ways; the table is exact, so its negatives are words that look alike.
/// </summary>
public class EnglishWordFormsTests
{
    [Theory]
    // Irregular table.
    [InlineData("goose", "geese")]
    [InlineData("burn", "burnt")]
    [InlineData("go", "went")]
    [InlineData("go", "gone")]
    [InlineData("went", "gone")]
    [InlineData("child", "children")]
    [InlineData("be", "was")]
    [InlineData("is", "were")]
    [InlineData("pay", "paid")]
    [InlineData("withhold", "withheld")]
    [InlineData("good", "best")]
    [InlineData("lie", "lay")]
    [InlineData("leave", "left")]
    [InlineData("mouse", "mice")]
    // Suffix rules.
    [InlineData("goose", "gooses")]
    [InlineData("goose", "goosed")]
    [InlineData("goose", "goosing")]
    [InlineData("burn", "burned")]
    [InlineData("burn", "burning")]
    [InlineData("burn", "burns")]
    [InlineData("go", "goes")]
    [InlineData("go", "going")]
    [InlineData("do", "does")]
    [InlineData("box", "boxes")]
    [InlineData("try", "tried")]
    [InlineData("try", "tries")]
    [InlineData("stop", "stopped")]
    [InlineData("stop", "stopping")]
    [InlineData("make", "making")]
    [InlineData("die", "dying")]
    [InlineData("big", "bigger")]
    [InlineData("big", "biggest")]
    [InlineData("happy", "happier")]
    [InlineData("nice", "nicest")]
    [InlineData("wolf", "wolves")]
    [InlineData("knife", "knives")]
    [InlineData("chairman", "chairmen")]
    // Through both: a regular form of an irregular one's base.
    [InlineData("geese", "gooses")]
    [InlineData("went", "goes")]
    [InlineData("burnt", "burning")]
    public void AreForms(string a, string b)
    {
        EnglishWordForms.AreForms(a, b).Should().BeTrue($"'{a}' and '{b}' are forms of one word");
        EnglishWordForms.AreForms(b, a).Should().BeTrue("the relation is symmetric");
    }

    [Theory]
    [InlineData("went", "want")]
    [InlineData("went", "wentworth")]
    [InlineData("go", "god")]
    [InlineData("go", "good")]
    [InlineData("goose", "gooseberry")]
    [InlineData("goose", "moose")]
    [InlineData("geese", "cheese")]
    [InlineData("burn", "burden")]
    [InlineData("be", "bed")]
    [InlineData("be", "bee")]
    [InlineData("is", "it")]
    [InlineData("child", "chilled")]
    [InlineData("mouse", "mousse")]
    [InlineData("leave", "lefty")]
    [InlineData("paid", "pain")]
    [InlineData("class", "clas")]
    [InlineData("the", "thing")]
    [InlineData("she", "shed")]
    [InlineData("bre", "bring")]
    public void AreNotForms(string a, string b)
    {
        EnglishWordForms.AreForms(a, b).Should().BeFalse($"'{a}' and '{b}' are different words");
        EnglishWordForms.AreForms(b, a).Should().BeFalse("the relation is symmetric");
    }

    [Fact]
    public void TheTable_IsExact_ItHasNoRuleOfItsOwn()
    {
        // 'feet' is the table's; 'meet' and 'met' are another entry; neither reaches 'foot'.
        EnglishWordForms.AreForms("foot", "feet").Should().BeTrue();
        EnglishWordForms.AreForms("feet", "meet").Should().BeFalse();
        EnglishWordForms.AreForms("foot", "met").Should().BeFalse();
        // 'lay' is a form of lie and a word of its own; 'laid' is lay's, not lie's.
        EnglishWordForms.AreForms("lay", "laid").Should().BeTrue();
        EnglishWordForms.AreForms("lie", "laid").Should().BeFalse();
    }

    [Fact]
    public void TheStemmer_CanOverMatch_WhichIsWhyTheOptionIsOff()
    {
        // The documented cost of the suffix rules: 'number' reads as numb + er.
        EnglishWordForms.AreForms("numb", "number").Should().BeTrue();
    }

    [Theory]
    [InlineData("a")]
    [InlineData("go")]
    [InlineData("x2")]
    [InlineData("straße")]
    public void ShortOrNonAsciiWords_HaveNoStems(string word)
    {
        EnglishWordForms.Stems(word).Should().BeEmpty();
        EnglishWordForms.Keys(word).Should().Contain(word);
    }

    [Fact]
    public void AShortStem_CountsOnlyWhenTheTableHasItAsABase()
    {
        // 'goes' less -es is 'go', a base; 'bus' less -s is 'bu', which is not.
        EnglishWordForms.Keys("goes").Should().Contain("go");
        EnglishWordForms.Keys("bus").Should().NotContain("bu");
    }
}
