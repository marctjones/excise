using SkiaSharp;

namespace Excise.ReferenceTools;

/// <summary>
/// Result from an external reference renderer subprocess.
/// </summary>
internal sealed record ReferenceRenderResult(
    SKBitmap? Bitmap,
    string Status,
    string? ErrorMessage,
    long ElapsedMs,
    long? PeakWorkingSetBytes = null,
    long? CpuMs = null);
