using System.CommandLine;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Filters.Jbig2;
using Excise.Core.Graphics;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.ImageInspection;
using Excise.Rendering;
using Excise.ReferenceTools;
using SkiaSharp;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Excise.Cli.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Excise.Rendering.Tests")]

namespace Excise.RenderTools;

partial class Program
{
    private const long CorpusFallbackMaxPixelCount = 32L * 1024L * 1024L;
    private const long VisualVectorMaxPixelCount = 2L * 1024L * 1024L;

    static Task<int> Main(string[] args) => RunAsync(args);

    internal static Task<int> RunAsync(string[] args)
    {
        Excise.Core.Xfa.XfaForms.Enable();
        Environment.ExitCode = 0;
        var rootCommand = new RootCommand("excise renderer/conformance utility commands")
        {
            CreateDrawCommand(),
            CreateDemoCommand(),
            CreateJbig2ClassifyCommand(),
            CreateCorpusScanCommand(),
            CreateRenderQualityScanCommand(),
            CreateRenderQualityClassifyCommand(),
            CreateContractManifestAgreementCommand(),
            CreateGuiDisplayHotspotsCommand(),
            CreateCorpusHotspotsCommand(),
            CreateBenchmarkSuiteCommand(),
            CreateReferencePerformanceCommand(),
            CreateRenderStepCompareCommand(),
            CreateProfileWorkflowsCommand(),
            CreateAnnotationBenchCommand(),
            CreatePdfiumRenderCommand(),
            CreateAppleRenderCommand(),
            CreateDamagedRecoveryCommand(),
            CreateXfaLayoutCommand(),
            CreateSaveLossesCommand(),
            CreateCopyBenchCommand(),
        };

        var parserExitCode = rootCommand.Parse(args).Invoke();
        var handlerExitCode = Environment.ExitCode;
        return Task.FromResult(parserExitCode != 0 ? parserExitCode : handlerExitCode);
    }

    /// <summary>
    /// <c>Excise.RenderTools pdfium-render --pdf X --page N --dpi D --output out.png</c>
    ///
    /// <para>The out-of-process host for PDFium. PDFium is distributed as a
    /// library only — pdfium_test is not in the binary release — so the only way
    /// to run Chrome's renderer without linking it into the caller is to host it
    /// ourselves. PdfiumNativeReferenceRenderer spawns this verb; a pdfium crash
    /// then costs one child process and a render, instead of the whole test host
    /// and every result of a four-hour run (#1369).</para>
    ///
    /// <para>This process sets EXCISE_PDFIUM_INPROC for itself, which is the
    /// only way to reach the P/Invoke path. Nothing else should set it.</para>
    /// </summary>
    static Command CreatePdfiumRenderCommand()
    {
        var pdfOption = new Option<FileInfo>("--pdf") { Description = "PDF to render", Required = true };
        var pageOption = new Option<int>("--page") { Description = "1-based page number", DefaultValueFactory = _ => 1 };
        var dpiOption = new Option<int>("--dpi") { Description = "Render resolution", DefaultValueFactory = _ => 150 };
        var annotsOption = new Option<bool>("--annots") { Description = "Pass FPDF_ANNOT so annotations are drawn" };
        var passwordOption = new Option<string?>("--password") { Description = "User password" };
        var outputOption = new Option<FileInfo>("--output", "-o") { Description = "PNG to write", Required = true };

        var command = new Command("pdfium-render", "Render one page with PDFium, out of process (#1369)")
        {
            pdfOption, pageOption, dpiOption, annotsOption, passwordOption, outputOption,
        };

        command.SetAction(parseResult =>
        {
            var pdf = parseResult.GetValue(pdfOption)!;
            var page = parseResult.GetValue(pageOption);
            var dpi = parseResult.GetValue(dpiOption);
            var annots = parseResult.GetValue(annotsOption);
            var password = parseResult.GetValue(passwordOption);
            var output = parseResult.GetValue(outputOption)!;

            // The switch that unlocks the P/Invoke path in the renderer.
            Environment.SetEnvironmentVariable("EXCISE_PDFIUM_INPROC", "1");

            var result = Excise.ReferenceTools.PdfiumNativeReferenceRenderer
                .TryRenderPage(pdf.FullName, page, dpi, password, annots);
            if (result.Bitmap == null)
            {
                Console.Error.WriteLine($"pdfium-render: {result.Status} {result.ErrorMessage}");
                Environment.ExitCode = 3;
                return;
            }

            using var bitmap = result.Bitmap;
            WritePng(bitmap, output);
        });

        return command;
    }

    /// <summary>
    /// The out-of-process host for Apple's renderer (#2333), so a crash on a
    /// damaged file costs one render. AppleReferenceRenderer spawns this verb.
    /// </summary>
    static Command CreateAppleRenderCommand()
    {
        var pdfOption = new Option<FileInfo>("--pdf") { Description = "PDF to render", Required = true };
        var pageOption = new Option<int>("--page") { Description = "1-based page number", DefaultValueFactory = _ => 1 };
        var dpiOption = new Option<int>("--dpi") { Description = "Render resolution", DefaultValueFactory = _ => 150 };
        var passwordOption = new Option<string?>("--password") { Description = "User password" };
        var outputOption = new Option<FileInfo>("--output", "-o") { Description = "PNG to write", Required = true };

        var command = new Command("apple-render", "Render one page with Apple's PDFKit, out of process (macOS)")
        {
            pdfOption, pageOption, dpiOption, passwordOption, outputOption,
        };

        command.SetAction(parseResult =>
        {
            try
            {
                using var bitmap = Excise.ReferenceTools.AppleReferenceRenderer.RenderInProcess(
                    parseResult.GetValue(pdfOption)!.FullName,
                    parseResult.GetValue(pageOption),
                    parseResult.GetValue(dpiOption),
                    parseResult.GetValue(passwordOption));
                WritePng(bitmap, parseResult.GetValue(outputOption)!);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"apple-render: {ex.Message}");
                Environment.ExitCode = 3;
            }
        });
        return command;
    }

    private static void WritePng(SkiaSharp.SKBitmap bitmap, FileInfo output)
    {
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(output.FullName);
        data.SaveTo(stream);
    }

    /// <summary>
    /// Excise.RenderTools draw <file> -o <output.pdf> - Add shapes to PDF (demo)
    /// </summary>
    static Command CreateDrawCommand()
    {
        var fileArg = new Argument<FileInfo>("file") { Description = "PDF file" };
        var outputOption = new Option<FileInfo>("--output", "-o")
        {
            Description = "Output PDF file",
            Required = true,
        };
        var rectOption = new Option<string?>("--rect") { Description = "Add rectangle: x,y,w,h (in points)" };
        var colorOption = new Option<string>("--color")
        {
            Description = "Fill color: black, red, green, blue",
            DefaultValueFactory = _ => "black",
        };

        var command = new Command("draw", "Add shapes to PDF (demo of graphics API)")
        {
            fileArg,
            outputOption,
            rectOption,
            colorOption
        };

        command.SetAction(parseResult =>
        {
            var file = parseResult.GetValue(fileArg)!;
            var output = parseResult.GetValue(outputOption)!;
            var rect = parseResult.GetValue(rectOption);
            var color = parseResult.GetValue(colorOption)!;
            if (!file.Exists)
            {
                Console.Error.WriteLine($"File not found: {file.FullName}");
                return;
            }

            try
            {
                using var doc = PdfDocument.Open(file.FullName);
                var page = doc.GetPage(1);

                using var graphics = page.GetGraphics();

                var brush = color.ToLower() switch
                {
                    "red" => PdfBrush.Red,
                    "green" => PdfBrush.Green,
                    "blue" => PdfBrush.Blue,
                    "white" => PdfBrush.White,
                    _ => PdfBrush.Black
                };

                if (rect != null)
                {
                    var parts = rect.Split(',');
                    if (parts.Length == 4 &&
                        double.TryParse(parts[0], out var x) &&
                        double.TryParse(parts[1], out var y) &&
                        double.TryParse(parts[2], out var w) &&
                        double.TryParse(parts[3], out var h))
                    {
                        Console.WriteLine($"Drawing rectangle at ({x}, {y}) size {w}x{h} with {color} fill");
                        graphics.DrawRectangle(x, y, w, h, brush);
                    }
                    else
                    {
                        Console.Error.WriteLine("Invalid rectangle format. Use: x,y,w,h");
                        return;
                    }
                }
                else
                {
                    // Default: draw a sample rectangle
                    Console.WriteLine("Drawing sample rectangle at (100, 100) size 200x100");
                    graphics.DrawRectangle(100, 100, 200, 100, brush);
                }

                graphics.Flush();
                doc.Save(output.FullName);
                Console.WriteLine($"Saved to: {output.FullName}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
            }
        });

        return command;
    }


    /// <summary>
    /// Excise.RenderTools demo - Run interactive demos
    /// </summary>
    static Command CreateDemoCommand()
    {
        var command = new Command("demo", "Run interactive demos of Excise.Core capabilities");

        command.SetAction(_ =>
        {
            Console.WriteLine("=== Excise.Core Demo ===");
            Console.WriteLine();

            // Demo 1: Create PDF in memory
            Console.WriteLine("1. Creating PDF in memory...");
            var pdfBytes = CreateSamplePdf();
            Console.WriteLine($"   Created {pdfBytes.Length} byte PDF");

            // Demo 2: Parse and extract info
            Console.WriteLine();
            Console.WriteLine("2. Parsing PDF structure...");
            using var doc = PdfDocument.Open(pdfBytes);
            Console.WriteLine($"   Version: {doc.Version}");
            Console.WriteLine($"   Pages: {doc.PageCount}");

            // Demo 3: Extract text
            Console.WriteLine();
            Console.WriteLine("3. Extracting text...");
            var text = doc.GetPage(1).Text;
            Console.WriteLine($"   Text: \"{text.Trim()}\"");

            // Demo 4: Get letter positions
            Console.WriteLine();
            Console.WriteLine("4. Letter positions (first 5)...");
            var letters = doc.GetPage(1).Letters;
            foreach (var letter in letters.Take(5))
            {
                Console.WriteLine($"   '{letter.Value}' at ({letter.StartX:F1}, {letter.StartY:F1})");
            }

            // Demo 5: Add graphics
            Console.WriteLine();
            Console.WriteLine("5. Adding graphics...");
            var page = doc.GetPage(1);
            using var g = page.GetGraphics();
            g.DrawRectangle(50, 50, 100, 50, PdfBrush.Red);
            g.DrawLine(50, 50, 150, 100, PdfPen.Black);
            g.Flush();
            Console.WriteLine("   Added red rectangle and black line");

            // Demo 6: Save modified PDF
            Console.WriteLine();
            Console.WriteLine("6. Saving modified PDF...");
            var modifiedBytes = doc.SaveToBytes();
            Console.WriteLine($"   Modified PDF: {modifiedBytes.Length} bytes");

            // Demo 7: Render to image
            Console.WriteLine();
            Console.WriteLine("7. Rendering to image...");
            var renderer = new SkiaRenderer();
            using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });
            Console.WriteLine($"   Bitmap: {bitmap.Width} x {bitmap.Height} pixels");

            Console.WriteLine();
            Console.WriteLine("=== Demo Complete ===");
            Console.WriteLine();
            Console.WriteLine("Try these commands:");
            Console.WriteLine("  excise info <file.pdf>              - Show PDF info");
            Console.WriteLine("  excise text <file.pdf>              - Extract text");
            Console.WriteLine("  excise letters <file.pdf> -p 1      - Show letter positions");
            Console.WriteLine("  excise render <file.pdf> -o out.png - Render to image");
            Console.WriteLine("  Excise.RenderTools draw <file.pdf> -o out.pdf - Add shapes");
        });

        return command;
    }

    static byte[] CreateSamplePdf()
    {
        var content = "BT /F1 24 Tf 100 700 Td (Hello from Excise.Core!) Tj ET";

        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[6];

        offsets[1] = ms.Position;
        writer.WriteLine("1 0 obj");
        writer.WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[2] = ms.Position;
        writer.WriteLine("2 0 obj");
        writer.WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[3] = ms.Position;
        writer.WriteLine("3 0 obj");
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {content.Length} >>");
        writer.WriteLine("stream");
        writer.Write(content);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 6");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine("<< /Root 1 0 R /Size 6 >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }
}
