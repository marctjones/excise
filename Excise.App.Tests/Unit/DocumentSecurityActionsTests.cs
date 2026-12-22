using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="DocumentSecurityActions"/> against fakes (#2150): what happens before anything is
/// written. That the written file keeps the source's /P and /EncryptMetadata is pinned end to
/// end, with qpdf, by <c>DocumentPermissionEnforcementTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class DocumentSecurityActionsTests
{
    private sealed class FakeHost : IDocumentSecurityHost
    {
        public string DocumentName { get; set; } = string.Empty;
        public int DialogsShown { get; private set; }

        public Task ShowSecurityDialogAsync(SecurityDialogViewModel dialog)
        {
            DialogsShown++;
            return Task.CompletedTask;
        }

        public Task OpenSavedFileAsync(string path) => Task.CompletedTask;
    }

    private sealed class RecordingPicker : IFilePicker
    {
        public List<SaveFileRequest> SaveRequests { get; } = new();

        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> SaveFileAsync(SaveFileRequest request)
        {
            SaveRequests.Add(request);
            return Task.FromResult<string?>(null); // the user cancels
        }

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }

    private sealed class ConfirmDialog(bool answer) : IUserDialogService
    {
        public int Confirms { get; private set; }

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Confirms++;
            return Task.FromResult(answer);
        }
    }

    private static DocumentSecurityActions Create(FakeHost host, RecordingPicker picker, ConfirmDialog dialog)
    {
        var documents = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        return new(NullLogger.Instance, documents, picker, dialog, new ToastService(),
            OutgoingCopyTestFactory.Create(documents, dialog), host);
    }

    [FixedAvaloniaFact]
    public async Task TheDialog_IsNotShown_WithoutADocument()
    {
        var host = new FakeHost();
        var actions = Create(host, new RecordingPicker(), new ConfirmDialog(true));

        await actions.ShowSecurityDialogAsync();

        host.DialogsShown.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public async Task Apply_AsksForAPdfNamedAfterTheDocument_AndACancelWritesNothing()
    {
        var host = new FakeHost { DocumentName = "quarterly report.pdf" };
        var picker = new RecordingPicker();
        var actions = Create(host, picker, new ConfirmDialog(true));

        var result = await actions.ApplySecurityWithPickerAsync("u", "o", permissions: -4);

        result.Should().BeNull();
        var request = picker.SaveRequests.Should().ContainSingle().Subject;
        request.Title.Should().Be("Save Protected PDF As");
        request.SuggestedFileName.Should().Be("quarterly report_protected.pdf");
        request.DefaultExtension.Should().Be("pdf");
    }

    [FixedAvaloniaFact]
    public void TheSuggestedName_FallsBackToDocument_WhenTheHostHasNoName()
    {
        var actions = Create(new FakeHost { DocumentName = " " }, new RecordingPicker(), new ConfirmDialog(true));

        actions.SuggestSecuredFileName("_protected").Should().Be("document_protected.pdf");
    }

    [FixedAvaloniaFact]
    public async Task Remove_DeclinedAtTheConfirmation_NeverOpensThePicker()
    {
        var picker = new RecordingPicker();
        var dialog = new ConfirmDialog(false);
        var actions = Create(new FakeHost { DocumentName = "a.pdf" }, picker, dialog);

        var result = await actions.RemoveProtectionWithPickerAsync();

        result.Should().BeNull();
        dialog.Confirms.Should().Be(1);
        picker.SaveRequests.Should().BeEmpty("declining must stop before a save target is asked for");
    }

    [FixedAvaloniaFact]
    public async Task Remove_Confirmed_AsksForTheUnprotectedTarget()
    {
        var picker = new RecordingPicker();
        var actions = Create(new FakeHost { DocumentName = "a.pdf" }, picker, new ConfirmDialog(true));

        (await actions.RemoveProtectionWithPickerAsync()).Should().BeNull("the picker was cancelled");

        picker.SaveRequests.Should().ContainSingle().Which.Title.Should().Be("Save Unprotected PDF As");
    }
}
