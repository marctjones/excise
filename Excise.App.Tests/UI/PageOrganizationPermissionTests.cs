using System.Reactive.Linq;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>All GUI page mutations use the shared assemble authority before doing work (#1946).</summary>
public class PageOrganizationPermissionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-page-permissions-{Guid.NewGuid():N}");

    public PageOrganizationPermissionTests() => Directory.CreateDirectory(_tempDir);

    public static IEnumerable<object[]> PageOperations()
    {
        string[] operations =
        [
            // #2411: pages 2 and 3 are selected, so the page commands act on them.
            "RemovePagesCommand",
            "InsertPagesCommand:Before", "InsertPagesCommand:After", "InsertPagesCommand:End",
            "AddPagesFromFileAsync", "InsertPagesFromFileAsync",
            "MovePagesEarlierCommand", "MovePagesLaterCommand", "MovePagesToCommand",
            "MovePageAsync", "MoveCurrentPageAsync", "MoveSelectedPagesAsync",
            "RotatePageLeftCommand", "RotatePageRightCommand", "RotatePage180Command",
        ];
        foreach (var operation in operations)
        {
            yield return [operation, true, false];
            yield return [operation, false, false];
            yield return [operation, true, true];
        }
    }

    [FixedAvaloniaTheory]
    [MemberData(nameof(PageOperations))]
    public async Task GuiPageOperation_FollowsAssemblePermission_AndPreservesAllowedBehavior(
        string operation, bool assembleDenied, bool ignorePermissions)
    {
        var source = Path.Combine(_tempDir, "source.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 4);
        var protectedSource = Path.Combine(_tempDir, "protected.pdf");
        using (var document = PdfDocument.Open(source))
        {
            document.Save(protectedSource, new PdfEncryptionOptions
            {
                UserPassword = "",
                OwnerPassword = "page-operation-owner",
                Permissions = assembleDenied ? -4 & ~1024L : -4,
            });
        }
        var insertSource = Path.Combine(_tempDir, "insert.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(insertSource, "INSERTED_MARKER");
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        var toastService = new ToastService();
        var toasts = new List<ToastService.ToastEventArgs>();
        toastService.ToastRequested += (_, args) => toasts.Add(args);
        var vm = MainWindowViewModelTestFactory.Create(
            documentService: documentService,
            toastService: toastService,
            thumbnailPrewarmEnabled: false,
            settingsStore: new InMemorySettingsStore(),
            recentFilesStore: new InMemoryRecentFilesStore());
        try
        {
            await vm.LoadDocumentAsync(protectedSource);
            vm.IsDocumentLoaded.Should().BeTrue();
            vm.PageThumbnails.Should().HaveCount(4);
            vm.CurrentPageIndex = 1;
            vm.PageSelection.Mark(1, true);
            vm.PageSelection.Mark(2, true);
            vm.Permissions.IgnoreDocumentPermissions = ignorePermissions;
            var pickerCalls = 0;
            vm.PickPdfFilesOverride = _ =>
            {
                pickerCalls++;
                return Task.FromResult<IReadOnlyList<string>>([insertSource]);
            };
            vm.AnswerInsertPages(operation switch
            {
                "InsertPagesCommand:Before" => InsertPagesPosition.BeforeCurrent,
                "InsertPagesCommand:After" => InsertPagesPosition.AfterCurrent,
                _ => InsertPagesPosition.AtEnd,
            });
            var preserveRequests = 0;
            vm.ViewerRequests.PreserveReadingPositionRequested += (_, _) => preserveRequests++;
            toasts.Clear();
            var before = Arrangement(documentService.GetCurrentDocument()!);

            await RunAsync(vm, operation, insertSource);

            var blocked = assembleDenied && !ignorePermissions;
            if (blocked)
            {
                Arrangement(documentService.GetCurrentDocument()!).Should().Equal(before,
                    "a denied operation must preserve page content, order, count and rotation");
                vm.CurrentPageIndex.Should().Be(1);
                vm.PageThumbnails.Where(t => t.IsMarkedForPageOperation).Select(t => t.PageIndex)
                    .Should().Equal(1, 2);
                vm.History.CanUndo.Should().BeFalse();
                vm.FileState.HasUnsavedChanges.Should().BeFalse();
                pickerCalls.Should().Be(0, "denied insertion must be explained before asking for a source file");
                preserveRequests.Should().Be(0, "a refusal must not change the reading-position workflow");
                toasts.Should().ContainSingle().Which.Should().Match<ToastService.ToastEventArgs>(t =>
                    t.Message == "Blocked by document permissions"
                    && t.Severity == ToastService.ToastSeverity.Warning
                    && t.Details != null && t.Details.Contains("/P bit 11"));
            }
            else
            {
                Arrangement(documentService.GetCurrentDocument()!).Should().Equal(ExpectedArrangement(operation));
                vm.History.CanUndo.Should().BeTrue("an admitted mutation remains undoable");
                vm.FileState.HasUnsavedChanges.Should().BeTrue();
                toasts.Should().NotContain(t => t.Severity == ToastService.ToastSeverity.Error
                    || t.Message == "Blocked by document permissions");
            }
        }
        finally
        {
            vm.FileState.MarkSaved();
            await vm.CloseDocumentCommand.Execute();
        }
    }

    private static async Task RunAsync(MainWindowViewModel vm, string operation, string insertSource)
    {
        switch (operation)
        {
            case "RemovePagesCommand": await vm.PageOrganization.RemovePagesCommand.Execute(); break;
            case "InsertPagesCommand:Before" or "InsertPagesCommand:After" or "InsertPagesCommand:End":
                await vm.PageOrganization.InsertPagesCommand.Execute(); break;
            case "AddPagesFromFileAsync": await vm.PageOrganization.AddPagesFromFileAsync(insertSource); break;
            case "InsertPagesFromFileAsync": await vm.InsertPagesFromFileAsync(insertSource, 1); break;
            case "MovePagesEarlierCommand": await vm.PageOrganization.MovePagesEarlierCommand.Execute(); break;
            case "MovePagesLaterCommand": await vm.PageOrganization.MovePagesLaterCommand.Execute(); break;
            case "MovePagesToCommand":
                vm.AnswerDialog<MovePagesDialogViewModel>(async dialog =>
                {
                    dialog.MoveToStart = true;
                    await dialog.ConfirmCommand.Execute();
                });
                await vm.PageOrganization.MovePagesToCommand.Execute(); break;
            case "MovePageAsync": await vm.PageOrganization.MovePageAsync(0, 3); break;
            case "MoveCurrentPageAsync": await vm.PageOrganization.MoveCurrentPageAsync(3); break;
            case "MoveSelectedPagesAsync": await vm.PageOrganization.MoveSelectedPagesAsync(-1); break;
            case "RotatePageLeftCommand": await vm.PageOrganization.RotatePageLeftCommand.Execute(); break;
            case "RotatePageRightCommand": await vm.PageOrganization.RotatePageRightCommand.Execute(); break;
            case "RotatePage180Command": await vm.PageOrganization.RotatePage180Command.Execute(); break;
            default: throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    private static string[] Arrangement(PdfDocument document) =>
        Enumerable.Range(1, document.PageCount)
            .Select(page => $"{document.GetPage(page).Text.Trim()} @{document.GetPage(page).Rotation}").ToArray();

    private static string[] ExpectedArrangement(string operation)
    {
        string Page(int number, int rotation = 0) => $"Page {number} Content\nSecret on Page {number} @{rotation}";
        const string inserted = "INSERTED_MARKER @0";
        return operation switch
        {
            "RemovePagesCommand" => [Page(1), Page(4)],
            "InsertPagesCommand:End" or "AddPagesFromFileAsync" => [Page(1), Page(2), Page(3), Page(4), inserted],
            "InsertPagesCommand:Before" or "InsertPagesFromFileAsync" => [Page(1), inserted, Page(2), Page(3), Page(4)],
            "InsertPagesCommand:After" => [Page(1), Page(2), inserted, Page(3), Page(4)],
            "MovePagesEarlierCommand" or "MoveSelectedPagesAsync" => [Page(2), Page(3), Page(1), Page(4)],
            "MovePagesLaterCommand" => [Page(1), Page(4), Page(2), Page(3)],
            "MovePagesToCommand" => [Page(2), Page(3), Page(1), Page(4)],
            "MovePageAsync" => [Page(2), Page(3), Page(4), Page(1)],
            "MoveCurrentPageAsync" => [Page(1), Page(3), Page(4), Page(2)],
            "RotatePageLeftCommand" => [Page(1), Page(2, 270), Page(3, 270), Page(4)],
            "RotatePageRightCommand" => [Page(1), Page(2, 90), Page(3, 90), Page(4)],
            "RotatePage180Command" => [Page(1), Page(2, 180), Page(3, 180), Page(4)],
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
