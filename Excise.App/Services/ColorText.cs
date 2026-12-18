using Avalonia.Media;
using Excise.App.Models;

namespace Excise.App.Services;

/// <summary>
/// Reads a colour the user or a script wrote (#2150). It accepts what Avalonia's
/// <see cref="Color.TryParse(string, out Color)"/> accepts (<c>#RGB</c>, <c>#RRGGBB</c>,
/// <c>#AARRGGBB</c>, named colours), which is what the type-over colour command always took.
/// </summary>
internal static class ColorText
{
    public static bool TryParse(string text, out ArgbColor color)
    {
        if (Color.TryParse(text, out var parsed))
        {
            color = new ArgbColor(parsed.A, parsed.R, parsed.G, parsed.B);
            return true;
        }

        color = default;
        return false;
    }
}
