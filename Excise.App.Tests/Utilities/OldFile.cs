using AwesomeAssertions;

namespace Excise.App.Tests.Utilities;

/// <summary>
/// A file that is there before an export and is held open (#2903). An export that replaces it leaves what was
/// open as it was; one that writes over it changes that, and would leave a cut-off file on a full disk.
/// </summary>
internal sealed class OldFile : IDisposable
{
    private const string Text = "the old file";
    private readonly FileStream _open;

    public OldFile(string path)
    {
        File.WriteAllText(path, Text);
        _open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    public void ShouldBeReplacedNotWrittenOver()
    {
        _open.Position = 0;
        new StreamReader(_open).ReadToEnd().Should().Be(Text);
    }

    public void Dispose() => _open.Dispose();
}
