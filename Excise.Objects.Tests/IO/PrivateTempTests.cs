using System;
using System.IO;
using AwesomeAssertions;
using Excise.Objects.IO;
using Xunit;

namespace Excise.Objects.Tests.IO;

/// <summary>#2096 (SEC-004..007): document-derived temp files live where only the current user can go.</summary>
public class PrivateTempTests
{
    [Fact]
    public void Root_IsARandomlyNamedDirectoryUnderTheSystemTempPath()
    {
        var root = PrivateTemp.Root;

        Directory.Exists(root).Should().BeTrue();
        Path.GetFileName(root).Should().StartWith("excise-");
        Path.GetFileName(root).Length.Should().BeGreaterThanOrEqualTo("excise-".Length + 6,
            "CreateTempSubdirectory adds a random suffix, so the name cannot be predicted or pre-created");
        Path.GetFullPath(Path.GetDirectoryName(root)!).TrimEnd(Path.DirectorySeparatorChar)
            .Should().Be(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar));
        PrivateTemp.Root.Should().Be(root, "one directory per process");
    }

    [Fact]
    public void Root_OnUnix_IsReadableAndEnterableOnlyByItsOwner()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows");
        if (OperatingSystem.IsWindows())
            return; // unreachable after the skip; also satisfies the CA1416 platform-guard analyzer

        File.GetUnixFileMode(PrivateTemp.Root).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            "group and other must have no access to the directory that holds the staged document data");
    }

    [Fact]
    public void FilesWrittenUnderRoot_CanBeWrittenReadAndDeleted()
    {
        var path = Path.Combine(PrivateTemp.Root, $"probe-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });

        File.ReadAllBytes(path).Should().Equal(1, 2, 3);
        File.Delete(path);
        File.Exists(path).Should().BeFalse();
    }
}
