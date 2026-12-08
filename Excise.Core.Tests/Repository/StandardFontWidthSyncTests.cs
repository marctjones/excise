using System.Text.Json;
using AwesomeAssertions;
using Excise.Core.Fonts;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// #1143: the standard-14 widths exist twice, in <see cref="StandardFontMetrics"/> and in
/// tests/redaction-corpus/std14-widths.json, which scripts/gen-redaction-corpus.py reads. A silent drift
/// between them corrupts the redaction recall benchmark. Every face and code 32-126 in the JSON must match.
/// </summary>
public class StandardFontWidthSyncTests
{
    [Fact]
    public void CorpusGeneratorWidths_MatchStandardFontMetrics()
    {
        var path = Path.Combine(RepoText.Root, "tests", "redaction-corpus", "std14-widths.json");
        var faces = JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(path))!;
        faces.Keys.Should().Contain(new[] { "Helvetica", "Times-Roman", "Courier" });

        var drift = new List<string>();
        foreach (var (face, widths) in faces)
        {
            widths.Should().HaveCount(95, $"{face} lists codes 32-126");
            for (var i = 0; i < widths.Length; i++)
            {
                if (!StandardFontMetrics.TryGetWidth(face, i + 32, out var width))
                    drift.Add($"{face} code {i + 32}: no width in StandardFontMetrics");
                else if (width != widths[i])
                    drift.Add($"{face} code {i + 32}: json={widths[i]} StandardFontMetrics={width}");
            }
        }
        drift.Should().BeEmpty();
    }
}
