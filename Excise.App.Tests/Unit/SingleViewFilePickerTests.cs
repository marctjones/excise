using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// The Android file picker paths that do not need a device (#2820). Opening a
/// content URI is <see cref="UI.OpenedCopiesTests"/>. A real device stays on #2806.
/// </summary>
public sealed class SingleViewFilePickerTests
{
    [Fact]
    public async Task Open_WithNoStorage_ReturnsNothing()
    {
        var picker = Create();

        var paths = await picker.OpenFilesAsync(new OpenFilesRequest { Title = "Open" });

        paths.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAs_WithNoStorage_ReturnsNothing()
    {
        var picker = Create();

        var path = await picker.SaveFileAsync(new SaveFileRequest { Title = "Save as", IsSaveAs = true });

        path.Should().BeNull();
    }

    [Fact]
    public async Task Save_ThatIsNotSaveAs_SaysItIsNotAvailable()
    {
        var toasts = new List<string>();
        var picker = Create(toasts);

        var path = await picker.SaveFileAsync(new SaveFileRequest { Title = "Save", IsSaveAs = false });

        path.Should().BeNull();
        toasts.Should().Equal("This is not available on this device yet");
    }

    [Fact]
    public async Task PickFolder_SaysItIsNotAvailable()
    {
        var toasts = new List<string>();
        var picker = Create(toasts);

        var path = await picker.PickFolderAsync("Choose a folder");

        path.Should().BeNull();
        toasts.Should().Equal("This is not available on this device yet");
    }

    private static SingleViewFilePicker Create(List<string>? toasts = null)
    {
        var host = new FakeWindowHost();
        var toast = new ToastService();
        if (toasts != null)
            toast.ToastRequested += (_, e) => toasts.Add(e.Message);
        var copies = new OpenedCopies(new UI.OpenedCopiesTests.FakeDocuments(), NullLogger<OpenedCopies>.Instance);
        return new SingleViewFilePicker(host, copies, toast, NullLogger<SingleViewFilePicker>.Instance);
    }
}
