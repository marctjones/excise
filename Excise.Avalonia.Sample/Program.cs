using System;
using Avalonia;

namespace Excise.Avalonia.Sample;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Excise.Core.Xfa.XfaForms.Enable();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
