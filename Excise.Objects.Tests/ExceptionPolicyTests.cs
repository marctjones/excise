using System;
using System.IO;
using System.Threading;
using AwesomeAssertions;
using Excise.Objects.Parsing;

namespace Excise.Objects.Tests;

/// <summary>#2365: the one filter every broad catch in Excise.Core uses.</summary>
public class ExceptionPolicyTests
{
    [Fact]
    public void FatalAndCancellationExceptions_AreNeverRecoverable()
    {
        ExceptionPolicy.IsRecoverable(new OutOfMemoryException()).Should().BeFalse();
        ExceptionPolicy.IsRecoverable(new OperationCanceledException()).Should().BeFalse();
        // HttpClient timeouts and Task cancellation derive from it.
        ExceptionPolicy.IsRecoverable(new System.Threading.Tasks.TaskCanceledException()).Should().BeFalse();
        ExceptionPolicy.IsRecoverable(new InsufficientExecutionStackException()).Should().BeFalse();
        ExceptionPolicy.IsRecoverable(new ThreadInterruptedException()).Should().BeFalse();
    }

    [Fact]
    public void MalformedInputExceptions_AreRecoverable()
    {
        ExceptionPolicy.IsRecoverable(new PdfParseException("bad xref")).Should().BeTrue();
        ExceptionPolicy.IsRecoverable(new FormatException()).Should().BeTrue();
        ExceptionPolicy.IsRecoverable(new InvalidDataException()).Should().BeTrue();
        ExceptionPolicy.IsRecoverable(new IndexOutOfRangeException()).Should().BeTrue();
        ExceptionPolicy.IsRecoverable(new InvalidOperationException()).Should().BeTrue();
    }
}
