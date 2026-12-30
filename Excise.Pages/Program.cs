using Excise.Rendering;

namespace Excise.Pages;

internal static class Program
{
    /// <summary>The same on every system. A main thread has 1 MB on Windows and 8 MB elsewhere.</summary>
    private const int StackBytes = 8 * 1024 * 1024;

    private static int Main()
    {
        Excise.Core.Xfa.XfaForms.Enable();
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        // Only answers may go to standard output, so anything a library prints goes to standard error.
        Console.SetOut(Console.Error);
        SkiaRenderer.WarmInstalledFontFamiliesInBackground();

        var exitCode = 0;
        var worker = new Thread(() => exitCode = Run(input, output, Console.Error), StackBytes);
        worker.Start();
        worker.Join();
        return exitCode;
    }

    /// <summary>Answer questions until the input ends. 1 when the input breaks off or is no message.</summary>
    internal static int Run(Stream input, Stream output, TextWriter log)
    {
        using var program = new PageProgram(log);
        try
        {
            while (Message.Read(input, PageProgram.MaxFileBytes) is { } question)
                program.Answer(question).Write(output);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            log.WriteLine($"stopped: {ex.Message}");
            return 1;
        }
    }
}
