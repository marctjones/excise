using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Excise.App.Services.Host;

/// <summary>
/// Where a dialog appears (#2678): in its own window on the desktop, or as a panel over the page
/// where the system gives an app one screen and no windows.
/// </summary>
internal interface IDialogSurface
{
    /// <summary>A dialog around <paramref name="content"/>, not shown yet.</summary>
    IShownDialog CreateDialog(string title, Control content);
}

/// <summary>One dialog on an <see cref="IDialogSurface"/>.</summary>
internal interface IShownDialog
{
    /// <summary>The width the dialog asks for. A panel is never wider than the screen.</summary>
    double Width { get; set; }

    /// <summary>Raised once the dialog is on screen and its controls can take focus.</summary>
    event EventHandler? Opened;

    /// <summary>Close the dialog; <see cref="ShowAsync{T}"/> returns <paramref name="result"/>.</summary>
    void Close(object? result = null);

    /// <summary>
    /// Show the dialog and wait for it to close. Closed without a result, by Back or the title
    /// bar, it returns the default of <typeparamref name="T"/>, which every caller treats as Cancel.
    /// </summary>
    Task<T> ShowAsync<T>();
}
