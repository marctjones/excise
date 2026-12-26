using AwesomeAssertions;

namespace Excise.Repository.Tests;

public class OwnershipScannerTests
{
    [Fact]
    public void A_file_over_the_line_threshold_is_reported()
    {
        var text = LongClass("TooLong", OwnershipThresholds.FileLines + 1);
        var findings = OwnershipScanner.Scan([("TooLong.cs", text)]);
        findings.Should().Contain(f => f.Kind == FindingKind.FileLines && f.Subject == "TooLong.cs");
    }

    [Fact]
    public void A_type_over_the_line_threshold_is_reported_across_partials()
    {
        var half = OwnershipThresholds.TypeLines / 2 + 10;
        var findings = OwnershipScanner.Scan(
        [
            ("Split.cs", LongClass("Split", half, partial: true)),
            ("Split.More.cs", LongClass("Split", half, partial: true)),
        ]);
        findings.Should().Contain(f => f.Kind == FindingKind.TypeLines && f.Subject == "Split");
    }

    [Fact]
    public void A_function_over_the_line_threshold_is_reported()
    {
        var body = string.Join('\n', Enumerable.Repeat("        n++;", OwnershipThresholds.FunctionLines));
        var text = $$"""
            class Holder
            {
                void Work()
                {
            {{body}}
                }
            }
            """;
        var findings = OwnershipScanner.Scan([("Holder.cs", text)]);
        findings.Should().Contain(f => f.Kind == FindingKind.FunctionLines && f.Subject.Contains("Work", StringComparison.Ordinal));
    }

    [Fact]
    public void A_type_split_across_many_partial_files_is_reported()
    {
        var files = Enumerable.Range(0, OwnershipThresholds.PartialFiles)
            .Select(i => ($"Wide.Part{i}.cs", $"partial class Wide {{ int P{i} => {i}; }}\n"))
            .ToArray();
        var findings = OwnershipScanner.Scan(files);
        findings.Should().Contain(f => f.Kind == FindingKind.PartialFiles && f.Subject == "Wide");
    }

    [Fact]
    public void Mixed_feature_areas_on_one_type_are_reported()
    {
        var text = """
            partial class Shell
            {
                void OpenSession() {}
                void StartPrint() {}
                void SaveRecovery() {}
                void SignSignature() {}
            }
            """;
        var findings = OwnershipScanner.Scan(
        [
            ("Shell.Session.cs", text),
            ("Shell.Printing.cs", "partial class Shell { void PrintAgain() {} }\n"),
            ("Shell.Recovery.cs", "partial class Shell { void Recover() {} }\n"),
            ("Shell.Signatures.cs", "partial class Shell { void Sign() {} }\n"),
        ]);
        findings.Should().Contain(f => f.Kind == FindingKind.MixedOwnership && f.Subject == "Shell");
    }

    [Fact]
    public void A_command_id_table_is_not_mixed_ownership()
    {
        var text = """
            static class CommandIds
            {
                public const string SearchOpen = "search.open";
                public const string Print = "document.print";
                public const string ApplyRedaction = "redaction.apply";
                public const string PlaceSignature = "annotation.placeSignature";
            }
            """;
        var findings = OwnershipScanner.Scan([("CommandIds.cs", text)]);
        findings.Should().NotContain(f => f.Kind == FindingKind.MixedOwnership);
    }

    [Fact]
    public void A_short_one_job_file_is_not_reported()
    {
        var findings = OwnershipScanner.Scan([("Walker.cs", "class Walker { void Step() { } }\n")]);
        findings.Should().BeEmpty();
    }

    [Fact]
    public void Format_is_not_the_Forms_feature_area()
    {
        FeatureAreas.AreaOf("Format").Should().BeNull();
        FeatureAreas.AreaOf("MainWindowViewModel.Printing").Should().Be("Print");
    }

    private static string LongClass(string name, int lines, bool partial = false)
    {
        var keyword = partial ? "partial class" : "class";
        var filler = string.Join('\n', Enumerable.Repeat("    // line", Math.Max(0, lines - 3)));
        return $"{keyword} {name}\n{{\n{filler}\n}}\n";
    }
}
