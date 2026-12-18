using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Excise.App.Models;

namespace Excise.App.Converters;

/// <summary>
/// <see cref="ArgbColor"/> to a solid brush, so view-models hold no Avalonia media types (#2150).
/// </summary>
internal sealed class ArgbColorToBrushConverter : IValueConverter
{
    public static readonly ArgbColorToBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ArgbColor c ? new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B)) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
