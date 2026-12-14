using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Excise.App.Converters;

/// <summary>
/// <see cref="ViewModels.MenuEntry.IsRadio"/> to the MenuItem's toggle type, so the record stays
/// free of Avalonia types (#2150).
/// </summary>
internal sealed class MenuEntryToggleTypeConverter : IValueConverter
{
    public static readonly MenuEntryToggleTypeConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? MenuItemToggleType.Radio : MenuItemToggleType.None;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
