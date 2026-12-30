using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using F = Excise.TestSupport.XfaStaticFillFixtures;

namespace Excise.Core.Tests.Document;

/// <summary>What a program gets that opens an XFA form and doesn't use Excise.Xfa.</summary>
public class WithoutXfaTests
{
    [Fact]
    public void AnXfaForm_TakesNoValue_AndAnOrdinaryFormDoes()
    {
        var without = new WithoutXfa();
        using var xfa = PdfDocument.Open(new MemoryStream(F.Build()));
        var field = xfa.GetAcroForm()!.Fields[0];

        ((Action)(() => without.EnsureValueWritable(xfa, "new", field.FullName))).Should().Throw<InvalidOperationException>().WithMessage("*XfaForms.Enable()*");
        ((Action)(() => without.TrySetValue(xfa, field, "new"))).Should().Throw<InvalidOperationException>();
        ((Action)(() => without.TakeValue(xfa, field, "new"))).Should().Throw<InvalidOperationException>();

        using var ordinary = PdfDocument.Open(new MemoryStream(F.Build()));
        ordinary.Catalog.ResolveDictionary(ordinary, "AcroForm")!.Remove("XFA");
        var plain = ordinary.GetAcroForm()!.Fields[0];
        without.TrySetValue(ordinary, plain, "new").Should().BeFalse("the field itself takes the value");
        without.TakeValue(ordinary, plain, "new").Should().BeEmpty();
    }
}
