using AwesomeAssertions;
using Excise.App.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Unit;

/// <summary>#2385: the app-wide handler for exceptions nothing else caught.</summary>
public sealed class CrashReporterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-crash-{Guid.NewGuid():N}");
    private readonly List<(string Title, string Message)> _shown = [];

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private CrashReporter Create() =>
        new(NullLogger.Instance, _dir, (title, message) => _shown.Add((title, message)));

    [Fact]
    public void ARecoverableUiException_IsReportedAndShown_AndTheAppCarriesOn()
    {
        var handled = Create().HandleUiException(new InvalidOperationException("boom"));

        handled.Should().BeTrue("the user can still save the open documents");
        var report = Directory.GetFiles(_dir, "crash-*.txt").Should().ContainSingle().Subject;
        File.ReadAllText(report).Should().Contain("InvalidOperationException").And.Contain("boom");
        _shown.Should().ContainSingle().Which.Message.Should().Contain(report);
    }

    [Fact]
    public void OutOfMemory_IsReported_ButNotHandled()
    {
        var handled = Create().HandleUiException(new OutOfMemoryException());

        handled.Should().BeFalse("ExceptionPolicy: out-of-memory must end the process");
        Directory.GetFiles(_dir, "crash-*.txt").Should().ContainSingle();
        _shown.Should().BeEmpty();
    }

    [Fact]
    public void OnlyTheNewestReportsAreKept()
    {
        var reporter = Create();
        for (var i = 0; i < 25; i++)
            reporter.Report(new InvalidOperationException($"crash {i}"), "test");

        Directory.GetFiles(_dir, "crash-*.txt").Length.Should().Be(20);
    }
}
