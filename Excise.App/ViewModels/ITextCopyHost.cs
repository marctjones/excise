using System;
using Excise.Avalonia.Controls;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="TextCopyActions"/> needs from the window's view-model.</summary>
internal interface ITextCopyHost
{
    /// <summary>The live text selection; copying publishes it, a page copy replaces it.</summary>
    string SelectedText { get; set; }

    /// <summary>Makes the formatted version of <see cref="SelectedText"/> (#2621); null when it has none.</summary>
    Func<FormattedSelection>? FormatSelection { get; }

    /// <summary>The open document's path, read for the whole-page copy.</summary>
    string CurrentFilePath { get; }

    /// <summary>The page on screen, copied whole when nothing is selected.</summary>
    int CurrentPageIndex { get; }
}
