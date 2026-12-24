using System;
using System.IO;
using System.Runtime.Versioning;
using AwesomeAssertions;
using Excise.App.Services.Printing;
using Excise.App.Workspace;
using Excise.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2708: a program with the name of one of excise's helpers, planted in the folder excise was started
/// in, is never run. It changes the current folder and PATH, which this serial test project allows.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PlantedProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-planted-").FullName;
    private readonly string _startFolder = Environment.CurrentDirectory;
    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private string Marker => Path.Combine(_folder, "ran");

    public PlantedProgramTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-ins are shell scripts");
        foreach (var name in new[] { "lp", "lpstat", "open", "xdg-open" })
        {
            var program = Path.Combine(_folder, name);
            File.WriteAllText(program, $"#!/bin/sh\n: > '{Marker}'\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Environment.CurrentDirectory = _folder;
        // An empty entry and "." both mean the current folder.
        Environment.SetEnvironmentVariable("PATH", ":.:");
    }

    public void Dispose()
    {
        Environment.CurrentDirectory = _startFolder;
        Environment.SetEnvironmentVariable("PATH", _path);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void PrintCommands_AreNotStartedFromTheCurrentFolder()
    {
        foreach (var command in new[] { "lp", "lpstat" })
            new CupsProcessRunner().Run(command, ["-e"], TimeSpan.FromSeconds(5)).Executed.Should().BeFalse();
        File.Exists(Marker).Should().BeFalse();
    }

    [Fact]
    public void FileManager_IsNotStartedFromTheCurrentFolder()
    {
        var document = Path.Combine(_folder, "a.pdf");
        File.WriteAllText(document, "");

        FileManagerReveal.Reveal(document, NullLogger.Instance);

        // Reveal does not wait for the program it starts.
        System.Threading.Thread.Sleep(300);
        File.Exists(Marker).Should().BeFalse();
    }

    [Fact]
    public void Find_ReturnsTheFullPathFromAnAbsolutePathEntry()
    {
        ProgramPath.Find("lp").Should().BeNull();
        ProgramPath.Find("./lp").Should().BeNull();

        Environment.SetEnvironmentVariable("PATH", ".:" + _folder);

        ProgramPath.Find("lp").Should().Be(Path.Combine(_folder, "lp"));
        new CupsProcessRunner().Run("lp", [], TimeSpan.FromSeconds(5)).Executed.Should().BeTrue();
        File.Exists(Marker).Should().BeTrue("the stand-in does run when it is really installed");
    }

    [Fact]
    public void Find_SkipsAFileThatIsNotExecutable()
    {
        File.WriteAllText(Path.Combine(_folder, "notes"), "");
        Environment.SetEnvironmentVariable("PATH", _folder);

        ProgramPath.Find("notes").Should().BeNull();
    }
}
