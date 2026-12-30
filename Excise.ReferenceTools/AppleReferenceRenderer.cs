using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Excise.ReferenceTools;

/// <summary>
/// Apple's renderer, the one Preview, Safari and Quick Look use (#2333). macOS only.
///
/// PDFKit draws the page, because plain <c>CGContextDrawPDFPage</c> leaves out
/// annotations, which every other reference draws. Like PDFium it runs in a
/// RenderTools child process (<c>apple-render</c>), so a crash on a damaged file
/// costs one render and not the whole scan.
///
/// It runs only when asked for, with <c>corpus-scan --extra-oracles apple</c>;
/// "all" does not include it, so recorded baselines keep their meaning.
/// </summary>
internal static class AppleReferenceRenderer
{
    /// <summary>Cache key part: the macOS version is the renderer's version.</summary>
    public static string InvocationSignature =>
        $"apple-pdfkit cropbox annots srgb macos={Environment.OSVersion.Version}";

    public static bool IsAvailable => OperatingSystem.IsMacOS() && PdfiumNativeReferenceRenderer.HostPath != null;

    public static ReferenceRenderResult TryRenderPage(
        string pdfPath, int pageNumber, int dpi, int timeoutMs = 120_000, string? userPassword = null)
    {
        var sw = Stopwatch.StartNew();
        if (!OperatingSystem.IsMacOS())
            return new ReferenceRenderResult(null, "UNAVAILABLE", "Apple's renderer exists only on macOS", 0);
        var host = PdfiumNativeReferenceRenderer.HostPath;
        if (host == null)
            return new ReferenceRenderResult(null, "HOST_MISSING",
                "Excise.RenderTools.dll not found; build it or set EXCISE_RENDERTOOLS_DLL", 0);

        var png = Path.Combine(Excise.Objects.IO.PrivateTemp.Root, $"excise-apple-{Guid.NewGuid():N}.png");
        try
        {
            var args = new List<string>
            {
                host, "apple-render",
                "--pdf", pdfPath,
                "--page", pageNumber.ToString(CultureInfo.InvariantCulture),
                "--dpi", dpi.ToString(CultureInfo.InvariantCulture),
                "--output", png,
            };
            if (!string.IsNullOrEmpty(userPassword)) { args.Add("--password"); args.Add(userPassword); }
            return ReferenceRender.RenderPng(sw, "apple", "dotnet", args, timeoutMs,
                () => File.Exists(png) ? png : null);
        }
        finally
        {
            try { File.Delete(png); } catch { /* best-effort cleanup */ }
        }
    }

    // ---- everything below runs only in the apple-render child process ----

    private const long MaxPixels = 100_000_000;
    private const long CropBox = 1;                       // kCGPDFCropBox and kPDFDisplayBoxCropBox
    private const uint BgraPremultiplied = 2 | (2 << 12); // AlphaPremultipliedFirst | ByteOrder32Little

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string PdfKit = "/System/Library/Frameworks/PDFKit.framework/PDFKit";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>Renders in this process. Call it only from the host verb.</summary>
    internal static SKBitmap RenderInProcess(string pdfPath, int pageNumber, int dpi, string? userPassword)
    {
        NativeLibrary.Load(PdfKit);
        var pool = objc_autoreleasePoolPush();
        try
        {
            var path = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(pdfPath));
            var url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, path, path.Length, false);
            var document = Send(Send(objc_getClass("PDFDocument"), Sel("alloc")), Sel("initWithURL:"), url);
            if (document == IntPtr.Zero) throw new InvalidOperationException("PDFKit could not open the file");

            var cgDocument = Send(document, Sel("documentRef"));
            if (!CGPDFDocumentIsUnlocked(cgDocument))
            {
                var password = Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), userPassword ?? "");
                Send(document, Sel("unlockWithPassword:"), password);
                if (!CGPDFDocumentIsUnlocked(cgDocument))
                    throw new InvalidOperationException("the file needs a password");
            }

            var pageCount = (long)Send(document, Sel("pageCount"));
            if (pageNumber < 1 || pageNumber > pageCount)
                throw new InvalidOperationException($"requested page {pageNumber} of {pageCount}");
            var page = Send(document, Sel("pageAtIndex:"), (IntPtr)(pageNumber - 1));
            var cgPage = Send(page, Sel("pageRef"));

            var box = CGPDFPageGetBoxRect(cgPage, (int)CropBox);
            var sideways = Math.Abs(CGPDFPageGetRotationAngle(cgPage) % 180) == 90;
            var scale = dpi / 72.0;
            var width = Math.Max(1, (int)Math.Round((sideways ? box.Height : box.Width) * scale));
            var height = Math.Max(1, (int)Math.Round((sideways ? box.Width : box.Height) * scale));
            if ((long)width * height > MaxPixels)
                throw new InvalidOperationException($"page is {width}x{height} pixels, over the limit");

            var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            bitmap.Erase(SKColors.White);
            var space = CGColorSpaceCreateWithName(Constant(CoreGraphics, "kCGColorSpaceSRGB"));
            var context = CGBitmapContextCreate(
                bitmap.GetPixels(), width, height, 8, bitmap.RowBytes, space, BgraPremultiplied);
            if (context == IntPtr.Zero) throw new InvalidOperationException("no bitmap context");
            CGContextScaleCTM(context, scale, scale);
            // Applies the page's rotation and box origin itself.
            Send(page, Sel("drawWithBox:toContext:"), (IntPtr)CropBox, context);
            CGContextRelease(context);
            return bitmap;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    private static IntPtr Constant(string library, string name) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(library), name));

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public double X, Y, Width, Height;
    }

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector, string a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector, IntPtr a, IntPtr b);
    [DllImport(CoreFoundation)]
    private static extern IntPtr CFURLCreateFromFileSystemRepresentation(
        IntPtr allocator, byte[] path, nint length, [MarshalAs(UnmanagedType.I1)] bool isDirectory);
    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGPDFDocumentIsUnlocked(IntPtr document);
    [DllImport(CoreGraphics)] private static extern CGRect CGPDFPageGetBoxRect(IntPtr page, int box);
    [DllImport(CoreGraphics)] private static extern int CGPDFPageGetRotationAngle(IntPtr page);
    [DllImport(CoreGraphics)] private static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
    [DllImport(CoreGraphics)]
    private static extern IntPtr CGBitmapContextCreate(
        IntPtr data, nint width, nint height, nint bitsPerComponent, nint bytesPerRow, IntPtr space, uint info);
    [DllImport(CoreGraphics)] private static extern void CGContextScaleCTM(IntPtr context, double sx, double sy);
    [DllImport(CoreGraphics)] private static extern void CGContextRelease(IntPtr context);
}
