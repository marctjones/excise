using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Excise.App.Models;
using FluentAvalonia.UI.Controls;

namespace Excise.App.Converters;

/// <summary>
/// <see cref="NoticeSeverity"/> to the FluentAvalonia info bar's severity, so view-models hold no
/// control types (#2150).
/// </summary>
internal sealed class NoticeSeverityToInfoBarConverter : IValueConverter
{
    public static readonly NoticeSeverityToInfoBarConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is NoticeSeverity.Warning ? FAInfoBarSeverity.Warning : FAInfoBarSeverity.Informational;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
