using System.Globalization;
using AwesomeAssertions;
using Xunit;

namespace Excise.TestSupport;

/// <summary>
/// Dates as PDF files write them, each with the same moment in ISO 8601. Compiled into the test projects that use it,
/// because this project has only the assertions of xUnit.
/// </summary>
public static class PdfDateCases
{
    public static TheoryData<string, string> Cases() => new()
    {
        { "D:2024", "2024-01-01T00:00:00+00:00" },
        { "D:202403", "2024-03-01T00:00:00+00:00" },
        { "D:20240102", "2024-01-02T00:00:00+00:00" },
        { "D:2024010203", "2024-01-02T03:00:00+00:00" },
        { "D:202401020304", "2024-01-02T03:04:00+00:00" },
        { "D:20240102030405", "2024-01-02T03:04:05+00:00" },
        { "D:20240102030405Z", "2024-01-02T03:04:05+00:00" },
        { "D:20240102030405Z00'00'", "2024-01-02T03:04:05+00:00" },
        { "D:20240102030405+05'00'", "2024-01-02T03:04:05+05:00" },
        { "D:20240102030405+05'00", "2024-01-02T03:04:05+05:00" },
        { "D:20240102030405+05'", "2024-01-02T03:04:05+05:00" },
        { "D:20240102030405-08'30'", "2024-01-02T03:04:05-08:30" },
        { "D:20240102030405-08'30", "2024-01-02T03:04:05-08:30" },
        // §7.9.4 EXAMPLE: December 23, 1998, 7:52 PM, U.S. Pacific Standard Time.
        { "D:199812231952-08'00", "1998-12-23T19:52:00-08:00" },
        { "D:199812231952-08'00'", "1998-12-23T19:52:00-08:00" },
        { "20240115120000", "2024-01-15T12:00:00+00:00" },
    };

    public static void AssertSame(DateTimeOffset? actual, string expectedIso)
    {
        var expected = DateTimeOffset.Parse(expectedIso, CultureInfo.InvariantCulture);
        actual.Should().NotBeNull();
        actual!.Value.EqualsExact(expected).Should().BeTrue($"{actual} should be {expected}");
    }
}
