using System.Runtime.CompilerServices;
using AwesomeAssertions;
using PublicApiGenerator;

namespace Excise.HiddenContent.Tests;

/// <summary>
/// The public members of Excise.HiddenContent against <c>PublicApi/Excise.HiddenContent.approved.txt</c>. To accept a deliberate
/// change, run this test with <c>APPROVE_PUBLIC_API=1</c> and commit the file (docs/API_STABILITY.md).
/// </summary>
public class PublicApiApprovalTests
{
    [Fact]
    public void ThePublicMembers_AreTheApprovedOnes()
    {
        var members = typeof(Excise.HiddenContent.HiddenContentScanner).Assembly
            .GeneratePublicApi(new ApiGeneratorOptions { IncludeAssemblyAttributes = false }).ReplaceLineEndings("\n").TrimEnd();
        var path = Path.Combine(Here(), "PublicApi", "Excise.HiddenContent.approved.txt");
        if (Environment.GetEnvironmentVariable("APPROVE_PUBLIC_API") == "1")
        {
            File.WriteAllText(path, members + "\n");
            return;
        }

        members.Should().Be(File.ReadAllText(path).ReplaceLineEndings("\n").TrimEnd());
    }

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
