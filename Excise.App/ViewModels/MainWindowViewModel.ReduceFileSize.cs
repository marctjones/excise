using System;
using System.Threading.Tasks;
using Excise.Core.Writing;

namespace Excise.App.ViewModels;

/// <summary>
/// #1550 — Document ▸ Reduce File Size…
/// </summary>
/// <remarks>
/// <para>Always writes a NEW file the user picks; the open document and its
/// source file are never changed, and the new file is not opened in their
/// place. The lossy presets are not reversible, so the original has to stay
/// where it is.</para>
/// <para>Runs only on saved content: a document with unsaved edits is refused,
/// so the copy is exactly "the file on disk, smaller" and the size comparison
/// the user sees is against that file. The optimizer itself works on a copy
/// reopened from an ordinary save (<see cref="PdfDocumentOptimizer.SaveOptimizedCopy"/>),
/// so it cannot see anything a save would not write — including text a
/// redaction removed.</para>
/// </remarks>
internal partial class MainWindowViewModel
{
    /// <summary>
    /// Test seam: supply the preset directly instead of showing the dialog.
    /// Returns <c>null</c> to simulate the user cancelling.
    /// </summary>
    internal Func<PdfOptimizationPreset?>? ReduceFileSizePresetOverride
    {
        get => ReduceSize.PresetOverride;
        set => ReduceSize.PresetOverride = value;
    }

    private Task ReduceFileSizeAsync() => ReduceSize.ReduceFileSizeAsync();

    /// <summary>
    /// Write a smaller copy of the open, saved document to
    /// <paramref name="outputPath"/> and tell the user the before/after size.
    /// Returns null when it failed (the user has been told why).
    /// </summary>
    internal Task<PdfOptimizationResult?> ReduceFileSizeToAsync(string outputPath, PdfOptimizationPreset preset) =>
        ReduceSize.ReduceFileSizeToAsync(outputPath, preset);

    internal static string DescribeReduceFileSizeResult(string outputPath, long beforeBytes, PdfOptimizationResult result) =>
        ReduceFileSizeActions.DescribeReduceFileSizeResult(outputPath, beforeBytes, result);

    internal static string FormatFileSize(long bytes) => ReduceFileSizeActions.FormatFileSize(bytes);

    internal static string SuggestReducedFilename(string currentFilePath) =>
        ReduceFileSizeActions.SuggestReducedFilename(currentFilePath);
}
