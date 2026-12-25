using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Excise.App.Threading;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.Android;

/// <summary>
/// Starts the app on Android (#2678). Android's own backup is off, because it would copy the open
/// document to the user's Google account, and Excise sends nothing anywhere.
/// </summary>
[Application(Label = "Excise", Icon = "@mipmap/appicon", AllowBackup = false)]
internal sealed class ExciseApplication(IntPtr handle, JniHandleOwnership ownership)
    : AvaloniaAndroidApplication<Excise.App.App>(handle, ownership)
{
    // As Excise.Desktop's Program.cs does, and before any command is created.
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        Excise.App.App.ContentDocuments = new AndroidContentDocuments(this);
        Excise.App.App.CreatePrinter = loggers =>
            new AndroidDocumentPrinter(() => MainActivity.Current, loggers.CreateLogger<AndroidDocumentPrinter>());
        return base.CustomizeAppBuilder(builder)
            .AfterSetup(_ => RxSchedulers.MainThreadScheduler = AvaloniaDispatcherScheduler.Instance)
            .LogToTrace();
    }
}

/// <summary>
/// The app's one screen. Android would otherwise build a new one each time the phone is turned.
/// Other apps can open their PDFs in it (#2679).
/// </summary>
[Activity(Label = "Excise", MainLauncher = true, Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    LaunchMode = LaunchMode.SingleTask, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "content", DataMimeType = "application/pdf")]
internal sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        // Android hands over the document that first started the app each time it builds the screen
        // again. The app has it already, perhaps with changes in it.
        if (savedInstanceState != null || Intent?.Flags.HasFlag(ActivityFlags.LaunchedFromHistory) == true)
            Intent = new Intent(Intent.ActionMain);
        base.OnCreate(savedInstanceState);
        Current = this;
    }

    /// <summary>The screen, while there is one.</summary>
    internal static MainActivity? Current { get; private set; }

    protected override void OnDestroy()
    {
        if (Current == this)
            Current = null;
        base.OnDestroy();
    }
}
