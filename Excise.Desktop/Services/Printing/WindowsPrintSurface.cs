using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SkiaSharp;

namespace Excise.App.Services.Printing;

/// <summary>
/// Hands finished pictures of sheets to Windows (#2374): to the dialog's preview as Direct3D surfaces, and
/// to the printer through Direct2D's print control. Direct2D only carries them; Excise draws them.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WindowsPrintSurface : IDisposable
{
    private const int HardwareDriver = 1;
    private const int SoftwareDriver = 5; // WARP
    private const uint BgraSupport = 0x20;
    private const uint Direct3DVersion = 7;
    private const int Bgra8 = 87;
    private const int Premultiplied = 1;
    private const int StandardRgb = 1;
    private const int LinearInterpolation = 1;
    private const uint ShaderResourceAndRenderTarget = 0x8 | 0x20;

    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid DxgiSurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    private static readonly Guid ImagingFactoryClass = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid ImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");

    private nint _device;

    internal WindowsPrintSurface()
    {
        if (CreateDevice(HardwareDriver, out _device) < 0)
            WindowsCom.Check(CreateDevice(SoftwareDriver, out _device));
    }

    /// <param name="previewTarget">The dialog's <c>IPrintPreviewDxgiPackageTarget</c>.</param>
    internal void ShowPreview(nint previewTarget, uint number, SKBitmap sheet, float dpi)
    {
        if (sheet.ColorType != SKColorType.Bgra8888)
            throw new ArgumentException($"Unexpected preview format {sheet.ColorType}.", nameof(sheet));

        var description = new TextureDescription
        {
            Width = (uint)sheet.Width,
            Height = (uint)sheet.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Bgra8,
            SampleCount = 1,
            BindFlags = ShaderResourceAndRenderTarget,
        };
        var pixels = new TextureData { Pixels = sheet.GetPixels(), RowBytes = (uint)sheet.RowBytes };
        nint texture = 0, surface = 0;
        try
        {
            WindowsCom.Check(((delegate* unmanaged<nint, TextureDescription*, TextureData*, nint*, int>)WindowsCom.Method(_device, 5))(
                _device, &description, &pixels, &texture));
            surface = WindowsCom.Query(texture, DxgiSurface);
            WindowsCom.Check(((delegate* unmanaged<nint, uint, nint, float, float, int>)WindowsCom.Method(previewTarget, 4))(
                previewTarget, number, surface, dpi, dpi));
        }
        finally
        {
            WindowsCom.Release(ref surface);
            WindowsCom.Release(ref texture);
        }
    }

    /// <summary>Start the document that goes to the printer.</summary>
    internal PrinterDocument StartDocument(nint packageTarget, float dpi) => new(_device, packageTarget, dpi);

    public void Dispose() => WindowsCom.Release(ref _device);

    private static int CreateDevice(int driver, out nint device) =>
        D3D11CreateDevice(0, driver, 0, BgraSupport, 0, 0, Direct3DVersion, out device, 0, 0);

    /// <summary>The pages on their way to the printer. Nothing prints before <see cref="Finish"/>.</summary>
    internal sealed class PrinterDocument : IDisposable
    {
        private nint _device;
        private nint _context;
        private nint _control;

        internal PrinterDocument(nint direct3D, nint packageTarget, float dpi)
        {
            nint dxgi = 0, imaging = 0;
            try
            {
                dxgi = WindowsCom.Query(direct3D, DxgiDevice);
                WindowsCom.Check(D2D1CreateDevice(dxgi, 0, out _device));
                WindowsCom.Check(CoCreateInstance(in ImagingFactoryClass, 0, 1, in ImagingFactory, out imaging));

                var properties = new PrintControlProperties { RasterDpi = dpi, ColorSpace = StandardRgb };
                nint context, control;
                WindowsCom.Check(((delegate* unmanaged<nint, int, nint*, int>)WindowsCom.Method(_device, 4))(_device, 0, &context));
                _context = context;
                WindowsCom.Check(((delegate* unmanaged<nint, nint, nint, PrintControlProperties*, nint*, int>)WindowsCom.Method(_device, 5))(
                    _device, imaging, packageTarget, &properties, &control));
                _control = control;
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                WindowsCom.Release(ref imaging);
                WindowsCom.Release(ref dxgi);
            }
        }

        internal void AddSheet(PrintSheetRaster sheet, double paperWidthInches, double paperHeightInches)
        {
            const float unitsPerInch = 96;
            var paper = new SizeF { Width = (float)(paperWidthInches * unitsPerInch), Height = (float)(paperHeightInches * unitsPerInch) };
            var place = sheet.Placement;
            var area = new RectF
            {
                Left = (float)(place.X * unitsPerInch),
                Top = (float)(place.Y * unitsPerInch),
                Right = (float)((place.X + place.Width) * unitsPerInch),
                Bottom = (float)((place.Y + place.Height) * unitsPerInch),
            };
            // A quarter right: what was the sheet's left edge is the paper's top edge.
            var transform = sheet.Turned
                ? new Matrix { M12 = 1, M21 = -1, X = paper.Width }
                : new Matrix { M11 = 1, M22 = 1 };

            var pixels = sheet.GetBgraPixels(out var width, out var height, out var stride);
            var format = new BitmapProperties { Format = Bgra8, Alpha = Premultiplied, DpiX = unitsPerInch, DpiY = unitsPerInch };
            var size = new SizeU { Width = (uint)width, Height = (uint)height };
            nint bitmap = 0, commands = 0;
            try
            {
                WindowsCom.Check(((delegate* unmanaged<nint, SizeU, nint, uint, BitmapProperties*, nint*, int>)WindowsCom.Method(_context, 57))(
                    _context, size, pixels, (uint)stride, &format, &bitmap));
                WindowsCom.Check(((delegate* unmanaged<nint, nint*, int>)WindowsCom.Method(_context, 67))(_context, &commands));

                SetTarget(commands);
                ((delegate* unmanaged<nint, void>)WindowsCom.Method(_context, 48))(_context); // BeginDraw
                ((delegate* unmanaged<nint, Matrix*, void>)WindowsCom.Method(_context, 30))(_context, &transform);
                ((delegate* unmanaged<nint, nint, RectF*, float, int, RectF*, void>)WindowsCom.Method(_context, 26))(
                    _context, bitmap, &area, 1, LinearInterpolation, null);
                var drawn = ((delegate* unmanaged<nint, ulong*, ulong*, int>)WindowsCom.Method(_context, 49))(_context, null, null); // EndDraw
                SetTarget(0);
                WindowsCom.Check(drawn);
                WindowsCom.Check(((delegate* unmanaged<nint, int>)WindowsCom.Method(commands, 5))(commands)); // Close

                WindowsCom.Check(((delegate* unmanaged<nint, nint, SizeF, nint, ulong*, ulong*, int>)WindowsCom.Method(_control, 3))(
                    _control, commands, paper, 0, null, null));
            }
            finally
            {
                WindowsCom.Release(ref commands);
                WindowsCom.Release(ref bitmap);
            }
        }

        internal void Finish() =>
            WindowsCom.Check(((delegate* unmanaged<nint, int>)WindowsCom.Method(_control, 4))(_control));

        public void Dispose()
        {
            WindowsCom.Release(ref _control);
            WindowsCom.Release(ref _context);
            WindowsCom.Release(ref _device);
        }

        private void SetTarget(nint image) =>
            ((delegate* unmanaged<nint, nint, void>)WindowsCom.Method(_context, 74))(_context, image);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureData
    {
        public nint Pixels;
        public uint RowBytes, SliceBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrintControlProperties
    {
        public int FontSubset;
        public float RasterDpi;
        public int ColorSpace;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapProperties
    {
        public int Format, Alpha;
        public float DpiX, DpiY;
        public int Options;
        public nint ColorContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeU
    {
        public uint Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeF
    {
        public float Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF
    {
        public float Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Matrix
    {
        public float M11, M12, M21, M22, X, Y;
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(
        nint adapter, int driver, nint software, uint flags, nint levels, uint levelCount, uint version,
        out nint device, nint level, nint context);

    [LibraryImport("d2d1.dll")]
    private static partial int D2D1CreateDevice(nint dxgiDevice, nint properties, out nint device);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid id, out nint instance);
}
