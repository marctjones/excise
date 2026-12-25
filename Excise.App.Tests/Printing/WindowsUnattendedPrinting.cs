using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Printing;

/// <summary>
/// Windows without its dialogs, to "Microsoft Print to PDF", which every Windows 10 and 11 has, writing to a
/// file. The pages go through the same Direct2D print control, or the same GDI job, as from the app.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsUnattendedPrinting(PrintRoute route) : IUnattendedPrinting
{
    internal const string PrinterName = "Microsoft Print to PDF";

    private readonly string _folder = Directory.CreateTempSubdirectory("excise-printed-").FullName;
    private string _file = "";

    public double Margin => 0;

    public IDocumentPrinter Answering(PrintChoice choice)
    {
        Assert.SkipUnless(
            PrinterSettings.InstalledPrinters.Cast<string>().Contains(PrinterName), $"the printer \"{PrinterName}\" is not installed");
        _file = Path.Combine(_folder, $"{Guid.NewGuid():N}.pdf");
        var dialogs = new Dialogs(choice, _file);
        return new WindowsDocumentPrinter(
            dialogs, new GdiPrintSpooler(NullLogger.Instance), NullLogger.Instance, isSupported: true, _ => 1,
            route == PrintRoute.Windows ? dialogs : null);
    }

    /// <summary>The file is written after the job was sent, so wait until it is whole.</summary>
    public async Task<ReceivedJob> ReceiveAsync()
    {
        for (var end = DateTime.UtcNow + UnattendedPrinting.JobTimeout; DateTime.UtcNow < end; await Task.Delay(200))
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(_file);
                if (bytes.Length > 0 && Encoding.Latin1.GetString(bytes[^Math.Min(64, bytes.Length)..]).Contains("%%EOF", StringComparison.Ordinal))
                    return new ReceivedJob(bytes, new Dictionary<string, string>());
            }
            catch (IOException)
            {
                // Not there yet, or still being written.
            }
        }
        throw new TimeoutException($"\"{PrinterName}\" wrote no whole file.");
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_folder, recursive: true);
        return ValueTask.CompletedTask;
    }

    private sealed class Dialogs(PrintChoice choice, string file) : IWindowsPrintDialog, IWindowsPrintSheetUi
    {
        private IReadOnlyList<PrintPageRange> Pages => choice.Pages is { } pages ? [pages] : [];

        /// <summary>The older dialog's answer.</summary>
        public WindowsPrintTicket Show(nint ownerHwnd, int pageCount)
        {
            var settings = new PrinterSettings { PrinterName = PrinterName, PrintToFile = true, PrintFileName = file };
            var kind = choice.Paper == PrintPaper.A4 ? PaperKind.A4 : PaperKind.Letter;
            settings.DefaultPageSettings.PaperSize = settings.PaperSizes.Cast<PaperSize>().First(paper => paper.Kind == kind);
            var native = settings.GetHdevmode(settings.DefaultPageSettings);
            try
            {
                settings.SetHdevmode(native); // as from the dialog, which answers with these
            }
            finally
            {
                _ = PrintDlgExInterop.GlobalFree(native);
            }
            return new(WindowsPrintDialogOutcome.Print, PrinterName, Pages, choice.Copies, Collate: true, settings);
        }

        /// <summary>The current dialog asks the app for a preview and then for the document, and so does this.</summary>
        public Task<DocumentPrintResult?> PrintAsync(
            nint window, double scale, PdfDocument document, PrintScalingMode scaling, string title, CancellationToken cancellationToken) =>
            Task.Run(
                () =>
                {
                    var pages = new WindowsPrintPages(document, scaling);
                    using var job = new WindowsPrintSheetUi.Job(pages, title, scale, NullLogger.Instance, cancellationToken);
                    var chosen = new PrintOptionsAnswer(choice.Paper, pages.StartsWide, Pages);
                    var preview = new PreviewTarget();
                    nint options = 0, previewTarget = 0, printer = 0;
                    try
                    {
                        options = WindowsCom.Expose<IPageDescriptionAnswer>(chosen);
                        previewTarget = WindowsCom.Expose<IPackageTargetAnswer>(preview);
                        WindowsCom.Check(((IPrintDocumentPageSource)job).GetPreviewPageCollection(previewTarget, out var collection));
                        WindowsCom.Release(ref collection);
                        WindowsCom.Check(((IPrintPreviewPageCollection)job).Paginate(1, options));
                        for (uint sheet = 1; sheet <= preview.SheetCount; sheet++)
                            WindowsCom.Check(((IPrintPreviewPageCollection)job).MakePage(sheet, 300, 400));
                        if (preview.SheetCount == 0 || !preview.Drawn.SequenceEqual(Enumerable.Range(1, preview.SheetCount)))
                            return DocumentPrintResult.Fail($"The preview has {preview.SheetCount} sheets and drew {string.Join(", ", preview.Drawn)}.");

                        printer = PrinterTarget.Open(title, file);
                        WindowsCom.Check(((IPrintDocumentPageSource)job).MakeDocument(options, printer));
                        return (DocumentPrintResult?)DocumentPrintResult.Printed;
                    }
                    finally
                    {
                        WindowsCom.Release(ref printer);
                        WindowsCom.Release(ref previewTarget);
                        WindowsCom.Release(ref options);
                    }
                },
                cancellationToken);
    }
}

/// <summary>A print job at "Microsoft Print to PDF", as Windows' dialog makes one, but into a file.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class PrinterTarget
{
    private const uint WriteNew = 0x1000 | 0x1 | 0x20; // STGM_CREATE | STGM_WRITE | STGM_SHARE_DENY_WRITE

    private static readonly Guid FactoryClass = new("348ef17d-6c81-4982-92b4-ee188a43867a");
    private static readonly Guid Factory = new("d2959bf7-b31b-4a3d-9600-712eb1335ba4");

    /// <returns>An <c>IPrintDocumentPackageTarget</c>. The caller releases it.</returns>
    internal static nint Open(string title, string file)
    {
        nint factory = 0, stream = 0, target;
        try
        {
            const uint inProcess = 1;
            WindowsCom.Check(CoCreateInstance(in FactoryClass, 0, inProcess, in Factory, out factory));
            WindowsCom.Check(SHCreateStreamOnFileEx(file, WriteNew, 0x80, 1, 0, out stream));
            fixed (char* printer = WindowsUnattendedPrinting.PrinterName, name = title)
            {
                WindowsCom.Check(((delegate* unmanaged<nint, char*, char*, nint, nint, nint*, int>)WindowsCom.Method(factory, 3))(
                    factory, printer, name, stream, 0, &target));
            }
            return target;
        }
        finally
        {
            WindowsCom.Release(ref stream);
            WindowsCom.Release(ref factory);
        }
    }

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid id, out nint instance);

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, int create, nint template, out nint stream);
}

// ── What Windows' dialog answers, for the parts Excise asks for ──
// Each interface has the id and the order of methods of the one it stands in for.

/// <summary><c>IInspectable</c>. The generator wants a base interface from its own assembly.</summary>
[GeneratedComInterface, Guid("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90")]
internal partial interface IInspectableAnswer
{
    [PreserveSig]
    int GetIids(out uint count, out nint ids);

    [PreserveSig]
    int GetRuntimeClassName(out nint name);

    [PreserveSig]
    int GetTrustLevel(out int level);
}

/// <summary><c>IPrintTaskOptionsCore</c>.</summary>
[GeneratedComInterface, Guid("1bdbb474-4ed1-41eb-be3c-72d18ed67337")]
internal unsafe partial interface IPageDescriptionAnswer : IInspectableAnswer
{
    [PreserveSig]
    int GetPageDescription(uint page, WindowsPageDescription* description);
}

/// <summary><c>IPrintTaskOptions2</c>.</summary>
[GeneratedComInterface, Guid("eb9b1606-9a36-4b59-8617-b217849262e1")]
internal partial interface IPageRangeAnswer : IInspectableAnswer
{
    [PreserveSig]
    int GetPageRangeOptions(out nint options);

    [PreserveSig]
    int GetCustomPageRanges(out nint ranges);
}

/// <summary>A list of page ranges. Excise calls it without asking for its id.</summary>
[GeneratedComInterface, Guid("6c1b1f0a-5d0c-4d5e-9f0b-0b6f6a6f3a11")]
internal partial interface IPageRangeListAnswer : IInspectableAnswer
{
    [PreserveSig]
    int GetAt(uint index, out nint range);

    [PreserveSig]
    int GetSize(out uint size);
}

/// <summary><c>IPrintPageRange</c>.</summary>
[GeneratedComInterface, Guid("f8a06c54-6e7c-51c5-57fd-0660c2d71513")]
internal partial interface IOnePageRangeAnswer : IInspectableAnswer
{
    [PreserveSig]
    int GetFirst(out int page);

    [PreserveSig]
    int GetLast(out int page);
}

/// <summary><c>IPrintDocumentPackageTarget</c>.</summary>
[GeneratedComInterface, Guid("1b8efec4-3019-4c27-964e-367202156906")]
internal partial interface IPackageTargetAnswer
{
    [PreserveSig]
    int GetPackageTargetTypes(out uint count, out nint types);

    [PreserveSig]
    int GetPackageTarget(in Guid type, in Guid id, out nint target);
}

/// <summary><c>IPrintPreviewDxgiPackageTarget</c>.</summary>
[GeneratedComInterface, Guid("1a6dd0ad-1e2a-4e99-a5ba-91f17818290e")]
internal partial interface IPreviewAnswer
{
    [PreserveSig]
    int SetJobPageCount(int type, uint count);

    [PreserveSig]
    int DrawPage(uint page, nint surface, float dpiX, float dpiY);

    [PreserveSig]
    int InvalidatePreview();
}

/// <summary>The choices in the dialog.</summary>
[GeneratedComClass, SupportedOSPlatform("windows")]
internal sealed partial class PrintOptionsAnswer(PrintPaper paper, bool landscape, IReadOnlyList<PrintPageRange> ranges)
    : IPageDescriptionAnswer, IPageRangeAnswer, IPageRangeListAnswer
{
    unsafe int IPageDescriptionAnswer.GetPageDescription(uint page, WindowsPageDescription* description)
    {
        const int unitsPerInch = 96, dpi = 600;
        var (width, height) = ((float)paper.Width * unitsPerInch, (float)paper.Height * unitsPerInch);
        if (landscape)
            (width, height) = (height, width);
        *description = new(width, height, 0, 0, width, height, dpi, dpi);
        return 0;
    }

    int IPageRangeAnswer.GetPageRangeOptions(out nint options)
    {
        const int notImplemented = unchecked((int)0x80004001);
        options = 0;
        return notImplemented;
    }

    int IPageRangeAnswer.GetCustomPageRanges(out nint list)
    {
        list = WindowsCom.Expose<IPageRangeListAnswer>(this);
        return 0;
    }

    int IPageRangeListAnswer.GetAt(uint index, out nint range)
    {
        range = WindowsCom.Expose<IOnePageRangeAnswer>(new PageRangeAnswer(ranges[(int)index]));
        return 0;
    }

    int IPageRangeListAnswer.GetSize(out uint size)
    {
        size = (uint)ranges.Count;
        return 0;
    }

    int IInspectableAnswer.GetIids(out uint count, out nint ids) => Inspectable.GetIids(out count, out ids);

    int IInspectableAnswer.GetRuntimeClassName(out nint name) => Inspectable.GetRuntimeClassName(out name);

    int IInspectableAnswer.GetTrustLevel(out int level) => Inspectable.GetTrustLevel(out level);
}

[GeneratedComClass]
internal sealed partial class PageRangeAnswer(PrintPageRange range) : IOnePageRangeAnswer
{
    int IOnePageRangeAnswer.GetFirst(out int page)
    {
        page = range.From;
        return 0;
    }

    int IOnePageRangeAnswer.GetLast(out int page)
    {
        page = range.To;
        return 0;
    }

    int IInspectableAnswer.GetIids(out uint count, out nint ids) => Inspectable.GetIids(out count, out ids);

    int IInspectableAnswer.GetRuntimeClassName(out nint name) => Inspectable.GetRuntimeClassName(out name);

    int IInspectableAnswer.GetTrustLevel(out int level) => Inspectable.GetTrustLevel(out level);
}

/// <summary>Says nothing about an object, which WinRT allows.</summary>
internal static class Inspectable
{
    internal static int GetIids(out uint count, out nint ids)
    {
        (count, ids) = (0, 0);
        return 0;
    }

    internal static int GetRuntimeClassName(out nint name)
    {
        name = 0;
        return 0;
    }

    internal static int GetTrustLevel(out int level)
    {
        level = 0;
        return 0;
    }
}

/// <summary>The preview in the dialog. It notes which sheets it was given.</summary>
[GeneratedComClass, SupportedOSPlatform("windows")]
internal sealed partial class PreviewTarget : IPackageTargetAnswer, IPreviewAnswer
{
    internal int SheetCount { get; private set; }

    internal List<int> Drawn { get; } = [];

    int IPackageTargetAnswer.GetPackageTargetTypes(out uint count, out nint types)
    {
        (count, types) = (0, 0);
        return 0;
    }

    int IPackageTargetAnswer.GetPackageTarget(in Guid type, in Guid id, out nint target)
    {
        target = WindowsCom.Expose<IPreviewAnswer>(this);
        return 0;
    }

    int IPreviewAnswer.SetJobPageCount(int type, uint count)
    {
        SheetCount = (int)count;
        return 0;
    }

    int IPreviewAnswer.DrawPage(uint page, nint surface, float dpiX, float dpiY)
    {
        if (surface != 0 && dpiX > 0 && dpiY > 0)
            Drawn.Add((int)page);
        return 0;
    }

    int IPreviewAnswer.InvalidatePreview() => 0;
}
