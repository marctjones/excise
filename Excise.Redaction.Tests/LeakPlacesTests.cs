using AwesomeAssertions;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>That a leak is reported in the right place: every trap of the carrier fixtures says where its text is.</summary>
public class LeakPlacesTests
{
    private static readonly Dictionary<string, string> Expected = """
        link.address: link-uri launch-action outline-uri
        comment.text: annotation-subj redact-overlaytext
        comment.author: annotation-author
        comment.look: annotation-appearance
        form.value: acroform-v acroform-dv acroform-rv acroform-opt-export acroform-opt-display acroform-v-appearance-redacted
        form.label: acroform-tu widget-mk-ca widget-mk-rc widget-mk-ac
        form.look: widget-appearance
        form.xfa: xfa-datasets xfa-template-default xfa-template-caption
        form.signature: signature-identity
        properties.info: info-title info-custom-key
        properties.metadata: xmp-description xmp-attribute
        properties.bookmark: outline-title
        properties.page-label: page-label-prefix
        page.text: ocg-hidden ocg-hidden-in-form
        hidden.attachment: attachment-name attachment-desc attachment-uf attachment-payload-text attachment-payload-csv attachment-page-af file-attachment-annotation
        structure.tag: structure-actualtext marked-content-actualtext structure-title figure-alt-image-no-mcid
        structure.script: field-javascript field-javascript-stream nonterminal-field-javascript document-javascript openaction-javascript
        structure.destination: named-destination-key legacy-dests-key
        structure.earlier-version: prior-revision
        structure.private-data: pieceinfo
        structure.unused-object: orphan-dictionary orphan-content-stream
        """.Split('\n').Select(line => line.Split(": ")).SelectMany(part => part[1].Split(' ').Select(id => (id, part[0]))).ToDictionary();

    public static TheoryData<string> Ids => [.. CarrierTrapFixtures.All.Select(trap => trap.Id)];

    [Theory]
    [MemberData(nameof(Ids))]
    public void ATrapsText_IsReportedInItsPlace(string id)
    {
        var trap = CarrierTrapFixtures.Get(id);

        var hits = SavedPdfLeakScanner.FindTerm(trap.Build(false), trap.Token);

        if (!Expected.TryGetValue(id, out var place)) Assert.Skip("no single place, or nothing that a search can read");
        hits.Should().NotBeEmpty();
        hits[0].Should().MatchRegex($@"\({System.Text.RegularExpressions.Regex.Escape(place)}( x\d+)?\)$");
    }
}
