using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Input;
using Excise.App.ViewModels;

namespace Excise.App.Tests.Utilities;

/// <summary>Every command a window offers: its view-model's own, and those of the features it holds (#3030).</summary>
internal static class WindowCommands
{
    /// <summary>The commands by property name. A command that is null is there too, as null.</summary>
    public static IReadOnlyDictionary<string, ICommand?> Of(MainWindowViewModel window)
    {
        var commands = new Dictionary<string, ICommand?>(StringComparer.Ordinal);
        var features = typeof(MainWindowViewModel)
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.PropertyType.Namespace == typeof(MainWindowViewModel).Namespace && p.PropertyType.IsClass)
            .Select(p => p.GetValue(window));
        foreach (var owner in features.Prepend(window).OfType<object>().Distinct())
            foreach (var property in owner.GetType().GetProperties())
                if (property.GetIndexParameters().Length == 0 && typeof(ICommand).IsAssignableFrom(property.PropertyType))
                    commands.TryAdd(property.Name, (ICommand?)property.GetValue(owner));
        return commands;
    }
}
