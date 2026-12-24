using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace Excise.App.Services.Printing;

// The interfaces Windows calls Excise through. Interface ids and method order are from Microsoft's
// metadata (Windows.Win32.winmd and Windows.Foundation.UniversalApiContract.winmd).

/// <summary>What every WinRT object answers.</summary>
[GeneratedComInterface, Guid("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90")]
internal partial interface IInspectableObject
{
    [PreserveSig]
    int GetIids(out uint count, out nint ids);

    [PreserveSig]
    int GetRuntimeClassName(out nint name);

    [PreserveSig]
    int GetTrustLevel(out int level);
}

/// <summary>Says an object may be called from any thread.</summary>
[GeneratedComInterface, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
internal partial interface IAgileObject;

[GeneratedComInterface, Guid("dedc0c30-f1eb-47df-aae6-ed5427511f01")]
internal partial interface IPrintDocumentSource : IInspectableObject;

[GeneratedComInterface, Guid("a96bb1db-172e-4667-82b5-ad97a252318f")]
internal partial interface IPrintDocumentPageSource
{
    [PreserveSig]
    int GetPreviewPageCollection(nint packageTarget, out nint pages);

    [PreserveSig]
    int MakeDocument(nint options, nint packageTarget);
}

[GeneratedComInterface, Guid("0b31cc62-d7ec-4747-9d6e-f2537d870f2b")]
internal partial interface IPrintPreviewPageCollection
{
    [PreserveSig]
    int Paginate(uint currentPage, nint options);

    [PreserveSig]
    int MakePage(uint page, float width, float height);
}

/// <summary><c>TypedEventHandler&lt;PrintManager, PrintTaskRequestedEventArgs&gt;</c>.</summary>
[GeneratedComInterface, Guid("8a8cb877-70c5-54ce-8b42-d790e2914859")]
internal partial interface IPrintTaskRequestedHandler
{
    [PreserveSig]
    int Invoke(nint manager, nint args);
}

[GeneratedComInterface, Guid("6c109fa8-5cb6-4b3a-8663-f39cb02dc9b4")]
internal partial interface IPrintTaskSourceRequestedHandler
{
    [PreserveSig]
    int Invoke(nint args);
}

/// <summary><c>TypedEventHandler&lt;PrintTask, PrintTaskCompletedEventArgs&gt;</c>.</summary>
[GeneratedComInterface, Guid("b0b02549-b9ad-5226-898a-7b563b46640c")]
internal partial interface IPrintTaskCompletedHandler
{
    [PreserveSig]
    int Invoke(nint task, nint args);
}

/// <summary><c>AsyncOperationCompletedHandler&lt;Boolean&gt;</c>.</summary>
[GeneratedComInterface, Guid("c1d3d1a2-ae17-5a5f-b5a2-bdcc8844889a")]
internal partial interface IBooleanOperationCompletedHandler
{
    [PreserveSig]
    int Invoke(nint operation, int status);
}

/// <summary>
/// Calls into Windows by position in an interface's method table: 3 for the first method of a COM
/// interface, 6 for a WinRT one.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsCom
{
    internal static readonly Guid PrintManagerInterop = new("c5435a42-8d43-4e7b-a68a-ef311e392087");
    internal static readonly Guid PrintManager = new("ff2a9694-8c99-44fd-ae4a-19d9aa9a0f0a");
    internal static readonly Guid BooleanOperation = new("cdb5efb3-5788-509d-9be1-71ccb8a3362a");
    internal static readonly Guid PrintTaskOptionsCore = new("1bdbb474-4ed1-41eb-be3c-72d18ed67337");
    internal static readonly Guid PrintTaskOptionsCoreProperties = new("c1b71832-9e93-4e55-814b-3326a59efce1");
    internal static readonly Guid PrintTaskOptionsCoreUI = new("62e69e23-9a1e-4336-b74f-3cc7f4cff709");
    internal static readonly Guid PrintTaskOptions2 = new("eb9b1606-9a36-4b59-8617-b217849262e1");
    internal static readonly Guid StandardPrintTaskOptionsStatic3 = new("bbf68e86-3858-41b3-a799-55dd9888d475");

    /// <summary>Both the target's id and its interface (<c>ID_PREVIEWPACKAGETARGET_DXGI</c>).</summary>
    internal static readonly Guid PreviewDxgiPackageTarget = new("1a6dd0ad-1e2a-4e99-a5ba-91f17818290e");

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>A reference to one interface of an object of ours. The caller releases it.</summary>
    internal static nint Expose<T>(object instance)
    {
        var unknown = Wrappers.GetOrCreateComInterfaceForObject(instance, CreateComInterfaceFlags.None);
        try
        {
            return Query(unknown, typeof(T).GUID);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    internal static nint Query(nint instance, Guid id)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(instance, in id, out var result));
        return result;
    }

    internal static void Release(ref nint instance)
    {
        if (instance != 0)
            Marshal.Release(instance);
        instance = 0;
    }

    internal static nint ActivationFactory(string name, Guid id)
    {
        using var text = new WindowsText(name);
        Marshal.ThrowExceptionForHR(RoGetActivationFactory(text.Handle, in id, out var factory));
        return factory;
    }

    internal static nint Method(nint instance, int slot) => (*(nint**)instance)[slot];

    /// <summary>A method whose only argument is what it returns.</summary>
    internal static T Get<T>(nint instance, int slot) where T : unmanaged
    {
        T value;
        Check(((delegate* unmanaged<nint, T*, int>)Method(instance, slot))(instance, &value));
        return value;
    }

    /// <summary>A method that takes one value and returns nothing.</summary>
    internal static void Put<T>(nint instance, int slot, T value) where T : unmanaged =>
        Check(((delegate* unmanaged<nint, T, int>)Method(instance, slot))(instance, value));

    internal static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint name, in Guid id, out nint factory);

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int WindowsCreateString(string text, uint length, out nint handle);

    [LibraryImport("combase.dll")]
    internal static partial int WindowsDeleteString(nint handle);
}

/// <summary>An <c>HSTRING</c>.</summary>
[SupportedOSPlatform("windows")]
internal readonly ref struct WindowsText
{
    internal WindowsText(string text)
    {
        WindowsCom.Check(WindowsCom.WindowsCreateString(text, (uint)text.Length, out var handle));
        Handle = handle;
    }

    internal nint Handle { get; }

    public void Dispose() => _ = WindowsCom.WindowsDeleteString(Handle);
}

/// <summary>
/// <c>PrintPageDescription</c>: the sheet as the dialog has it now, in 1/96 inch, already turned the way
/// the user chose.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct WindowsPageDescription
{
    internal readonly float Width, Height;
    internal readonly float PrintableX, PrintableY, PrintableWidth, PrintableHeight;
    internal readonly uint DpiX, DpiY;

    internal WindowsPageDescription(
        float width, float height, float x, float y, float printableWidth, float printableHeight, uint dpiX, uint dpiY)
    {
        (Width, Height, PrintableX, PrintableY) = (width, height, x, y);
        (PrintableWidth, PrintableHeight, DpiX, DpiY) = (printableWidth, printableHeight, dpiX, dpiY);
    }

    internal PrintDeviceGeometry ToGeometry() => new(
        Width / 96.0, Height / 96.0, PrintableX / 96.0, PrintableY / 96.0, PrintableWidth / 96.0, PrintableHeight / 96.0,
        DpiX, DpiY);
}

/// <summary>Reads and sets the choices in the print dialog.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsPrintOptions
{
    private const int LandscapeOrientation = 5;

    /// <param name="options">The dialog's <c>PrintTaskOptions</c>, by any of its interfaces.</param>
    internal static PrintDeviceGeometry Paper(nint options)
    {
        var core = WindowsCom.Query(options, WindowsCom.PrintTaskOptionsCore);
        try
        {
            WindowsPageDescription page;
            WindowsCom.Check(((delegate* unmanaged<nint, uint, WindowsPageDescription*, int>)WindowsCom.Method(core, 6))(core, 1, &page));
            return page.ToGeometry();
        }
        finally
        {
            WindowsCom.Release(ref core);
        }
    }

    /// <summary>The pages typed in the dialog. Empty for all, and on a Windows without that choice.</summary>
    internal static IReadOnlyList<PrintPageRange> Ranges(nint options)
    {
        var id = WindowsCom.PrintTaskOptions2;
        if (Marshal.QueryInterface(options, in id, out var options2) < 0)
            return [];
        nint list = 0;
        try
        {
            list = WindowsCom.Get<nint>(options2, 7);
            var ranges = new PrintPageRange[WindowsCom.Get<uint>(list, 7)];
            for (uint i = 0; i < ranges.Length; i++)
            {
                nint range;
                WindowsCom.Check(((delegate* unmanaged<nint, uint, nint*, int>)WindowsCom.Method(list, 6))(list, i, &range));
                try
                {
                    ranges[i] = new(WindowsCom.Get<int>(range, 6), WindowsCom.Get<int>(range, 7));
                }
                finally
                {
                    WindowsCom.Release(ref range);
                }
            }
            return ranges;
        }
        finally
        {
            WindowsCom.Release(ref list);
            WindowsCom.Release(ref options2);
        }
    }

    internal static void StartLandscape(nint options)
    {
        var properties = WindowsCom.Query(options, WindowsCom.PrintTaskOptionsCoreProperties);
        try
        {
            WindowsCom.Put(properties, 10, LandscapeOrientation);
        }
        finally
        {
            WindowsCom.Release(ref properties);
        }
    }

    /// <summary>Let the user type page numbers. The dialog leaves this out unless it is asked for.</summary>
    internal static void OfferPageRanges(nint options)
    {
        nint options2 = 0, ranges = 0, display = 0, shown = 0, names = 0, name = 0;
        try
        {
            options2 = WindowsCom.Query(options, WindowsCom.PrintTaskOptions2);
            ranges = WindowsCom.Get<nint>(options2, 6);
            WindowsCom.Put<byte>(ranges, 6, 1); // all pages
            WindowsCom.Put<byte>(ranges, 8, 0); // no "current page"
            WindowsCom.Put<byte>(ranges, 10, 1); // typed pages

            names = WindowsCom.ActivationFactory(
                "Windows.Graphics.Printing.StandardPrintTaskOptions", WindowsCom.StandardPrintTaskOptionsStatic3);
            name = WindowsCom.Get<nint>(names, 6);
            display = WindowsCom.Query(options, WindowsCom.PrintTaskOptionsCoreUI);
            shown = WindowsCom.Get<nint>(display, 6);
            WindowsCom.Put(shown, 14, name); // IVector<HSTRING>.Append
        }
        finally
        {
            _ = WindowsCom.WindowsDeleteString(name);
            WindowsCom.Release(ref shown);
            WindowsCom.Release(ref display);
            WindowsCom.Release(ref names);
            WindowsCom.Release(ref ranges);
            WindowsCom.Release(ref options2);
        }
    }
}
