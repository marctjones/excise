using SkiaSharp;

namespace Excise.Rendering;

/// <summary>A picture a render drew, and whether it is a photo.</summary>
/// <param name="Area">
/// Fractions of the displayed page's width and height, from its top left, cut to the render's clip.
/// </param>
internal readonly record struct DrawnPicture(SKRect Area, PhotoVerdict Verdict);

/// <summary>
/// Whether a picture is a photo; one per picture, shared by every render of it. A band may decode only
/// its own part of a picture (#2352), too little to judge by, so it counts as a photo until a render
/// has all of it.
/// </summary>
internal sealed class PhotoVerdict
{
    private volatile bool _isPhoto = true;

    internal bool IsPhoto => _isPhoto;

    internal bool IsSettled { get; private set; }

    internal void Settle(bool isPhoto)
    {
        _isPhoto = isPhoto;
        IsSettled = true;
    }
}
