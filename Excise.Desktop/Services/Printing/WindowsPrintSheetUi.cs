using System;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services.Printing;

/// <summary>The current Windows print dialog, with a preview. A seam for tests.</summary>
internal interface IWindowsPrintSheetUi
{
    /// <summary>
    /// Show it and complete when the job is sent, cancelled or failed. Null when it cannot be shown, for
    /// the caller to use the older dialog. Called on the UI thread.
    /// </summary>
    /// <param name="scale">How many pixels the window has for 1/96 inch.</param>
    Task<DocumentPrintResult?> PrintAsync(
        nint window, double scale, PdfDocument document, PrintScalingMode scaling, string title, CancellationToken cancellationToken);
}

/// <summary>
/// Prints through <c>PrintManager</c> (#2374): Windows shows the dialog and asks for the sheets, first at
/// screen size for its preview and then at the printer's resolution.
/// </summary>
/// <remarks>
/// WinRT is called directly, because its projection needs a Windows-only build of the app. The document
/// goes to the printer as pictures of the pages.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsPrintSheetUi(ILogger logger) : IWindowsPrintSheetUi
{
    private const int Failed = unchecked((int)0x80004005);

    public async Task<DocumentPrintResult?> PrintAsync(
        nint window, double scale, PdfDocument document, PrintScalingMode scaling, string title, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            return null;

        nint interop = 0, manager = 0, requested = 0, operation = 0, shown = 0;
        long registration = 0;
        try
        {
            using var job = new Job(new WindowsPrintPages(document, scaling), title, scale, logger, cancellationToken);
            try
            {
                interop = WindowsCom.ActivationFactory("Windows.Graphics.Printing.PrintManager", WindowsCom.PrintManagerInterop);
                manager = ForWindow(interop, 6, window, WindowsCom.PrintManager);
                requested = WindowsCom.Expose<IPrintTaskRequestedHandler>(job);
                registration = AddHandler(manager, 6, requested);
                operation = ForWindow(interop, 7, window, WindowsCom.BooleanOperation);
                shown = WindowsCom.Expose<IBooleanOperationCompletedHandler>(job);
                WindowsCom.Put(operation, 6, shown);
            }
#pragma warning disable CA1031 // whatever this dialog cannot do, the older one still can
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The Windows print dialog with preview is not available");
                return null;
            }
#pragma warning restore CA1031
            return await job.Finished;
        }
        finally
        {
            if (registration != 0)
                WindowsCom.Put(manager, 7, registration);
            WindowsCom.Release(ref shown);
            WindowsCom.Release(ref operation);
            WindowsCom.Release(ref requested);
            WindowsCom.Release(ref manager);
            WindowsCom.Release(ref interop);
        }
    }

    private static unsafe nint ForWindow(nint interop, int slot, nint window, Guid id)
    {
        nint result;
        WindowsCom.Check(((delegate* unmanaged<nint, nint, Guid*, nint*, int>)WindowsCom.Method(interop, slot))(interop, window, &id, &result));
        return result;
    }

    private static unsafe long AddHandler(nint instance, int slot, nint handler)
    {
        long registration;
        WindowsCom.Check(((delegate* unmanaged<nint, nint, long*, int>)WindowsCom.Method(instance, slot))(instance, handler, &registration));
        return registration;
    }

    /// <summary>
    /// One print: the object Windows calls for its task, its preview and its document. Nothing may be thrown
    /// back at Windows, so each call logs its error and returns it.
    /// </summary>
    [GeneratedComClass]
    internal sealed partial class Job(
        WindowsPrintPages pages, string title, double scale, ILogger logger, CancellationToken cancellationToken)
        : IPrintTaskRequestedHandler, IPrintTaskSourceRequestedHandler, IPrintTaskCompletedHandler, IBooleanOperationCompletedHandler,
            IPrintDocumentSource, IPrintDocumentPageSource, IPrintPreviewPageCollection, IAgileObject, IDisposable
    {
        private readonly TaskCompletionSource<DocumentPrintResult?> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _surfaceLock = new();
        private readonly Lock _previewLock = new();
        private WindowsPrintSurface? _surface;
        private nint _preview;
        private string? _error;

        internal Task<DocumentPrintResult?> Finished => _finished.Task;

        /// <summary>The dialog opened, or did not.</summary>
        int IBooleanOperationCompletedHandler.Invoke(nint operation, int status) => Answer("open", () =>
        {
            const int completed = 1;
            if (status != completed || WindowsCom.Get<byte>(operation, 8) == 0)
            {
                logger.LogWarning("Windows did not open its print dialog, status {Status}", status);
                _finished.TrySetResult(null);
            }
        });

        /// <summary>The dialog asks what there is to print.</summary>
        int IPrintTaskRequestedHandler.Invoke(nint manager, nint args) => Answer("start", () =>
        {
            nint request = 0, source = 0, task = 0, options = 0, completed = 0;
            try
            {
                request = WindowsCom.Get<nint>(args, 6);
                source = WindowsCom.Expose<IPrintTaskSourceRequestedHandler>(this);
                task = CreateTask(request, source);
                completed = WindowsCom.Expose<IPrintTaskCompletedHandler>(this);
                AddHandler(task, 15, completed);
                options = WindowsCom.Get<nint>(task, 8);
                Try("turn the paper", options, o =>
                {
                    if (pages.StartsWide)
                        WindowsPrintOptions.StartLandscape(o);
                });
                Try("offer page ranges", options, WindowsPrintOptions.OfferPageRanges);
            }
            finally
            {
                WindowsCom.Release(ref options);
                WindowsCom.Release(ref completed);
                WindowsCom.Release(ref task);
                WindowsCom.Release(ref source);
                WindowsCom.Release(ref request);
            }
        });

        /// <summary>The dialog asks for the document.</summary>
        int IPrintTaskSourceRequestedHandler.Invoke(nint args) => Answer("give the document", () =>
        {
            var source = WindowsCom.Expose<IPrintDocumentSource>(this);
            try
            {
                WindowsCom.Put(args, 7, source);
            }
            finally
            {
                WindowsCom.Release(ref source);
            }
        });

        int IPrintTaskCompletedHandler.Invoke(nint task, nint args) => Answer("finish", () =>
        {
            const int failed = 2, submitted = 3;
            var completion = WindowsCom.Get<int>(args, 6);
            logger.LogInformation("Windows print task ended with {Completion}", completion);
            _finished.TrySetResult(completion switch
            {
                submitted => DocumentPrintResult.Printed,
                failed when !cancellationToken.IsCancellationRequested => DocumentPrintResult.Fail(UiText.Format(Strings.PrintingFailed, _error ?? Strings.WindowsCouldNotSendTheDocument)),
                _ => DocumentPrintResult.Cancelled,
            });
        });

        int IPrintDocumentPageSource.GetPreviewPageCollection(nint packageTarget, out nint pageCollection)
        {
            nint collection = 0;
            var result = Answer("start the preview", () =>
            {
                lock (_previewLock)
                {
                    WindowsCom.Release(ref _preview);
                    _preview = PreviewTarget(packageTarget);
                }
                collection = WindowsCom.Expose<IPrintPreviewPageCollection>(this);
            });
            pageCollection = collection;
            return result;
        }

        int IPrintPreviewPageCollection.Paginate(uint currentPage, nint options) => Answer("count the sheets", () =>
        {
            // With no sheets the dialog has nothing to show, so wrong page numbers show the first page
            // until they are right; printing then refuses them.
            var paper = WindowsPrintOptions.Paper(options);
            var count = pages.Choose(paper, WindowsPrintOptions.Ranges(options));
            if (count == 0)
                count = pages.Choose(paper, [new PrintPageRange(1, 1)]);
            lock (_previewLock)
                SetPageCount(OpenPreview, (uint)count);
        });

        int IPrintPreviewPageCollection.MakePage(uint page, float width, float height) => Answer("draw the preview", () =>
        {
            // The dialog leaves the first choice of page to the application.
            var number = page == uint.MaxValue ? 1 : page;
            using var sheet = pages.Preview((int)number, Math.Max(1, (int)Math.Ceiling(width * scale)), cancellationToken);
            lock (_previewLock)
                Surface.ShowPreview(OpenPreview, number, sheet, sheet.Width / width * 96);
        });

        int IPrintDocumentPageSource.MakeDocument(nint options, nint packageTarget) => Answer("print", () =>
        {
            var paper = WindowsPrintOptions.Paper(options);
            var count = pages.Choose(paper, WindowsPrintOptions.Ranges(options));
            if (count == 0)
                throw new InvalidOperationException(WindowsDocumentPrinter.NoPagesMessage);

            using var document = Surface.StartDocument(
                packageTarget, (float)Math.Min(PrintPageLayout.MaxDeviceDpi, Math.Min(paper.DpiX, paper.DpiY)));
            for (var number = 1; number <= count; number++)
            {
                using var sheet = pages.Render(number, cancellationToken);
                document.AddSheet(sheet, paper.PaperWidth, paper.PaperHeight);
            }
            document.Finish();
        });

        int IInspectableObject.GetIids(out uint count, out nint ids)
        {
            (count, ids) = (0, 0);
            return 0;
        }

        int IInspectableObject.GetRuntimeClassName(out nint name)
        {
            name = 0; // an empty HSTRING
            return 0;
        }

        int IInspectableObject.GetTrustLevel(out int level)
        {
            level = 0;
            return 0;
        }

        public void Dispose()
        {
            lock (_previewLock)
                WindowsCom.Release(ref _preview);
            lock (_surfaceLock)
                _surface?.Dispose();
        }

        /// <summary>Windows may still ask for a picture while its dialog goes away.</summary>
        private nint OpenPreview => _preview != 0 ? _preview : throw new InvalidOperationException("The print preview is closed.");

        private WindowsPrintSurface Surface
        {
            get
            {
                lock (_surfaceLock)
                    return _surface ??= new WindowsPrintSurface();
            }
        }

        private unsafe nint CreateTask(nint request, nint source)
        {
            using var text = new WindowsText(string.IsNullOrWhiteSpace(title) ? "Excise document" : title);
            nint task;
            WindowsCom.Check(((delegate* unmanaged<nint, nint, nint, nint*, int>)WindowsCom.Method(request, 7))(request, text.Handle, source, &task));
            return task;
        }

        private static unsafe nint PreviewTarget(nint packageTarget)
        {
            var id = WindowsCom.PreviewDxgiPackageTarget;
            nint target;
            WindowsCom.Check(((delegate* unmanaged<nint, Guid*, Guid*, nint*, int>)WindowsCom.Method(packageTarget, 4))(packageTarget, &id, &id, &target));
            return target;
        }

        private static unsafe void SetPageCount(nint preview, uint count)
        {
            const int final = 0;
            WindowsCom.Check(((delegate* unmanaged<nint, int, uint, int>)WindowsCom.Method(preview, 3))(preview, final, count));
            WindowsCom.Check(((delegate* unmanaged<nint, int>)WindowsCom.Method(preview, 5))(preview)); // InvalidatePreview
        }

        private void Try(string what, nint options, Action<nint> set)
        {
            try
            {
                set(options);
            }
#pragma warning disable CA1031 // a choice this Windows lacks must not stop the print
            catch (Exception ex)
            {
                logger.LogInformation(ex, "This Windows print dialog cannot {What}", what);
            }
#pragma warning restore CA1031
        }

        private int Answer(string what, Action act)
        {
            try
            {
                act();
                return 0;
            }
#pragma warning disable CA1031 // see the class summary
            catch (Exception ex)
            {
                logger.LogError(ex, "Windows printing could not {What}", what);
                _error = ex.Message;
                return ex.HResult < 0 ? ex.HResult : Failed;
            }
#pragma warning restore CA1031
        }
    }
}
