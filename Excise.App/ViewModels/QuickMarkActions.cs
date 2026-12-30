using Avalonia.Media;
using Excise.Annotations;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Annotate ▸ Stamp ▸ Check, Cross, Dot and Today's Date (#2588): placed with the click-to-place
/// frame, one after another until Escape.
/// </summary>
internal sealed class QuickMarkActions
{
    /// <summary>
    /// The last height of a mark, and of a date below, in points, in every window while Excise is open. The
    /// first ones suit a form's boxes and 10 to 12 point text.
    /// </summary>
    private static double _markHeight = 12;
    private static double _dateHeight = 14;

    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly ToastService _toastService;
    private readonly IAnnotationHost _host;
    private readonly ISignatureHost _window;

    public QuickMarkActions(
        ILogger logger, PdfDocumentService documentService, ToastService toastService, IAnnotationHost host, ISignatureHost window)
    {
        _logger = logger;
        _documentService = documentService;
        _toastService = toastService;
        _host = host;
        _window = window;
        PlaceQuickMarkCommand = ReactiveCommand.CreateFromTask<string>(
            mark => PlaceAsync(Enum.Parse<PdfQuickMark>(mark)));
    }

    /// <summary>Place marks of the kind named by the parameter (<see cref="PdfQuickMark"/>) until Escape.</summary>
    public ReactiveCommand<string, Unit> PlaceQuickMarkCommand { get; }

    public Task PlaceAsync(PdfQuickMark mark)
    {
        if (!_documentService.IsDocumentLoaded || !_host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.PlacingAMark))
            return Task.CompletedTask;

        var (name, label) = mark switch
        {
            PdfQuickMark.Check => (Strings.CheckMark, "Check mark"),
            PdfQuickMark.Cross => (Strings.Cross2, "Cross"),
            PdfQuickMark.Dot => (Strings.Dot2, "Dot"),
            _ => (Strings.Date2, DateText(DateTime.Today, CultureInfo.CurrentCulture)),
        };
        var height = mark == PdfQuickMark.Date ? _dateHeight : _markHeight;
        return _window.BeginPlacementAsync(
            new PlacementRequest(name, Preview(mark, label), height * PdfQuickMarks.Aspect(mark, label), height,
                (page, rect) => Add(mark, name, label, page, rect))
            {
                Repeats = true,
                SizeUsed = (_, used) =>
                {
                    if (mark == PdfQuickMark.Date)
                        _dateHeight = used;
                    else
                        _markHeight = used;
                },
            });
    }

    /// <summary>
    /// The computer's short date, without what the standard PDF fonts cannot draw: invisible
    /// direction marks, and words such as the Bulgarian "г." after the year.
    /// </summary>
    internal static string DateText(DateTime date, CultureInfo culture)
    {
        var visible = string.Concat(date.ToString("d", culture).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format));
        var font = PdfFont.Helvetica(1);
        var text = string.Join(' ', visible.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(font.CanEncodeFully));
        return text.Any(char.IsAsciiDigit) ? text : date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>The mark itself, drawn by the page renderer from a page of its own.</summary>
    private static IImage Preview(PdfQuickMark mark, string label)
    {
        const double height = 100;
        var width = height * PdfQuickMarks.Aspect(mark, label);
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(width, height);
        document.AddQuickMark(1, new PdfRectangle(0, 0, width, height), mark, label);
        return SignaturePictures.ToPreview(document.GetPage(1));
    }

    private void Add(PdfQuickMark mark, string name, string label, int pageNumber, PdfRectangle rect)
    {
        PdfAnnotation AddTo() => _documentService.GetCurrentDocument()!.AddQuickMark(pageNumber, rect, mark, label);
        try
        {
            var annotation = AddTo();
            _host.MarkAnnotationEdited(pageNumber);
            _host.RecordAnnotationAdd(UiText.Format(Strings.Place2, name), pageNumber, annotation, AddTo);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error placing a quick mark");
            _toastService.ShowError(UiText.Format(Strings.TheCouldNotBePlaced, name), ex.Message);
        }
#pragma warning restore CA1031
    }
}
