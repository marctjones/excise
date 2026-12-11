using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2159: a failed open reports through the injected <see cref="IUserDialogService"/>,
/// not through a second dialog the view model built from
/// <c>Application.Current.ApplicationLifetime</c>. The old path could not be
/// observed in a headless test at all.
/// </summary>
[Collection("AvaloniaTests")]
public class OpenFailureDialogTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "excise-openfail-" + Guid.NewGuid().ToString("N"));

    public OpenFailureDialogTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* temp cleanup; the OS reclaims it */ }
    }

    private sealed class RecordingDialogService : IUserDialogService
    {
        public List<(string Title, string Message)> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add((title, message));
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(false);
    }

    [Fact]
    public async Task LoadDocument_OfAFileThatIsNotAPdf_ReportsThroughTheDialogService()
    {
        var path = Path.Combine(_tempDir, "not-a-pdf.pdf");
        await File.WriteAllTextAsync(path, "this is not a PDF at all");
        var dialog = new RecordingDialogService();
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog);

        await vm.LoadDocumentAsync(path);

        dialog.Messages.Should().ContainSingle()
            .Which.Title.Should().Be("Cannot Open PDF");
        vm.IsDocumentLoaded.Should().BeFalse();
    }
}
