using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Excise.App.Converters;

/// <summary>
/// A view-model's <c>IsRightToLeft</c> to a control's <see cref="FlowDirection"/>, so the view-model
/// stays free of Avalonia types (#2150).
/// </summary>
internal sealed class RightToLeftFlowDirectionConverter : IValueConverter
{
    public static readonly RightToLeftFlowDirectionConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
