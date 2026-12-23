using System;
using System.Globalization;
using System.Text;
using Avalonia.Input;
using Excise.Avalonia.Controls;

namespace Excise.App.Services.Host;

/// <summary>
/// Text leaving the app by Copy or by a drag (#2621): always as plain text, and as HTML and RTF
/// when its formatting is known. The receiving app takes the version it understands.
/// </summary>
internal sealed record CopiedText(string Text, FormattedSelection? Formatted)
{
    private static readonly DataFormat<byte[]> HtmlFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsMacOS() ? "public.html" : OperatingSystem.IsWindows() ? "HTML Format" : "text/html");

    private static readonly DataFormat<byte[]> RtfFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsMacOS() ? "public.rtf" : OperatingSystem.IsWindows() ? "Rich Text Format" : "text/rtf");

    internal DataTransfer ToDataTransfer()
    {
        var item = new DataTransferItem();
        if (Formatted is { } formatted)
        {
            // Best version first: some apps take the first one they can read.
            item.Set(RtfFormat, Encoding.ASCII.GetBytes(formatted.Rtf));
            item.Set(HtmlFormat, OperatingSystem.IsWindows()
                ? WindowsHtml(formatted.Html)
                : Encoding.UTF8.GetBytes(formatted.Html));
        }
        item.SetText(Text);
        var transfer = new DataTransfer();
        transfer.Add(item);
        return transfer;
    }

    /// <summary>
    /// Windows' "HTML Format": UTF-8 after a header that says, in bytes, where the document and the
    /// copied part of it start and end.
    /// </summary>
    internal static byte[] WindowsHtml(string html)
    {
        const string start = "<!--StartFragment-->", end = "<!--EndFragment-->";
        static string Header(int startHtml, int endHtml, int startFragment, int endFragment) => string.Create(
            CultureInfo.InvariantCulture,
            $"Version:0.9\r\nStartHTML:{startHtml:D10}\r\nEndHTML:{endHtml:D10}\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n");
        var offset = Header(0, 0, 0, 0).Length;
        int At(int index) => offset + Encoding.UTF8.GetByteCount(html.AsSpan(0, index));
        return Encoding.UTF8.GetBytes(Header(
            offset, At(html.Length),
            At(html.IndexOf(start, StringComparison.Ordinal) + start.Length),
            At(html.LastIndexOf(end, StringComparison.Ordinal))) + html);
    }
}
