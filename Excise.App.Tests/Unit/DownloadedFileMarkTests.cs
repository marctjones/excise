using System;
using System.Diagnostics;
using System.IO;
using AwesomeAssertions;
using Excise.App.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2683: reads the mark back the way the system does.</summary>
public sealed class DownloadedFileMarkTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-mark-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>The mark on <paramref name="path"/>, or null where the system has none.</summary>
    internal static string? Read(string path)
    {
        if (OperatingSystem.IsWindows())
            return File.Exists(path + DownloadedFileMark.WindowsStream) ? File.ReadAllText(path + DownloadedFileMark.WindowsStream) : null;
        if (!OperatingSystem.IsMacOS())
            return null;
        using var xattr = Process.Start(new ProcessStartInfo("/usr/bin/xattr", ["-p", DownloadedFileMark.MacAttribute, path])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var value = xattr.StandardOutput.ReadToEnd().Trim();
        xattr.WaitForExit();
        return xattr.ExitCode == 0 ? value : null;
    }

    internal static void ShouldBeMarked(string path)
    {
        if (OperatingSystem.IsMacOS())
            Read(path).Should().MatchRegex("^0081;[0-9a-f]{8};Excise;$");
        else if (OperatingSystem.IsWindows())
            Read(path).Should().Contain("ZoneId=3");
    }

    [Fact]
    public void AMarkedFile_CarriesTheMark_AndItsContentIsUntouched()
    {
        var path = Path.Combine(_folder, "Anhang ä (1).txt");
        File.WriteAllText(path, "content");
        Read(path).Should().BeNull("nothing marked it yet");

        DownloadedFileMark.Apply(path, NullLogger.Instance);

        ShouldBeMarked(path);
        File.ReadAllText(path).Should().Be("content");
    }

    [Fact]
    public void AFileThatCannotBeMarked_IsNotAnError()
    {
        var mark = () => DownloadedFileMark.Apply(Path.Combine(_folder, "missing", "file.txt"), NullLogger.Instance);

        mark.Should().NotThrow();
    }
}
