using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Xfa;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2636: India's LLP Form 1 holds elements of two template versions, and those of the second were ignored.</summary>
public class XfaTemplateNamespaceTests
{
    [Fact]
    public void ElementsOfAnotherTemplateVersion_AreRead_AndThePacketIsNotChanged()
    {
        var packet = XElement.Parse("""
            <template xmlns="http://www.xfa.org/schema/xfa-template/2.1/" xmlns:n="http://www.xfa.org/schema/xfa-template/2.2/">
              <subform name="form1"><field name="D"><ui><dateTimeEdit/><n:picture>DD/MM/YYYY</n:picture></ui><value><date/></value></field></subform>
            </template>
            """);
        var before = packet.ToString();

        var root = new XfaTemplate(packet, new XfaBudget(TimeSpan.FromSeconds(10), CancellationToken.None), new XfaReport()).Root;

        XfaFieldPictures.Picture(root.Child("field")!, "ui")!.Source.Should().Be("DD/MM/YYYY");
        packet.ToString().Should().Be(before, "a fill writes the packet back");
    }
}
