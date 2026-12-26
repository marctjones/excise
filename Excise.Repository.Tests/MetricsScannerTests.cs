using AwesomeAssertions;
using Excise.Metrics;

namespace Excise.Repository.Tests;

public class MetricsScannerTests
{
    [Fact]
    public void A_branching_function_reports_complexity_nesting_and_parameters()
    {
        const string text = """
            class Holder
            {
                int Work(PdfDocument document, int n)
                {
                    if (n > 0)
                    {
                        if (document is not null)
                            return n;
                    }

                    return 0;
                }
            }
            """;

        var snapshot = MetricsScanner.Scan([("Holder.cs", text)]);
        var work = snapshot.Functions.Should().ContainSingle(f => f.Name == "Holder.Work").Subject;
        work.Lines.Should().BeGreaterThan(5);
        work.CyclomaticComplexity.Should().BeGreaterThan(1);
        work.NestingDepth.Should().BeGreaterThanOrEqualTo(2);
        work.ParameterCount.Should().Be(2);
        work.OutsideTypes.Should().BeGreaterThan(0);
        work.Halstead.Length.Should().BeGreaterThan(0);
        work.Halstead.Volume.Should().BeGreaterThan(0);
        work.MaintainabilityIndex.Should().BeInRange(0, 100);
    }

    [Fact]
    public void A_primary_constructor_does_not_count_the_whole_type()
    {
        const string text = """
            class Letters(TextExtractor extractor)
            {
                int Work(int n)
                {
                    if (n > 0) return n;
                    return 0;
                }
            }
            """;

        var snapshot = MetricsScanner.Scan([("Letters.cs", text)]);
        var ctor = snapshot.Functions.Should().ContainSingle(f => f.Name == "Letters.ctor").Subject;
        ctor.Lines.Should().Be(1);
        ctor.ParameterCount.Should().Be(1);
        ctor.CyclomaticComplexity.Should().Be(1);
        snapshot.Functions.Should().Contain(f => f.Name == "Letters.Work" && f.CyclomaticComplexity > 1);
    }

    [Fact]
    public void A_type_and_its_module_are_reported()
    {
        const string text = """
            namespace Sample;

            class Reader
            {
                void Open() { }
            }
            """;

        var snapshot = MetricsScanner.Scan([("Excise.Core/Reader.cs", text)]);
        snapshot.Types.Should().Contain(t => t.Name == "Sample.Reader" && t.Kind == "type");
        snapshot.Modules.Should().Contain(m => m.Name == "Excise.Core" && m.Kind == "module");
        snapshot.Functions.Should().Contain(f => f.Name == "Sample.Reader.Open");
    }

    [Fact]
    public void Maintainability_uses_the_published_index_range()
    {
        Maintainability.Index(1, 1, 1).Should().Be(100);
        Maintainability.Index(1_000_000, 200, 2_000).Should().Be(0);
    }
}
