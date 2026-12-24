using System;
using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Excise.App.Threading;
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
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder)
            .AfterSetup(_ => RxSchedulers.MainThreadScheduler = AvaloniaDispatcherScheduler.Instance)
            .LogToTrace();
}

/// <summary>
/// The app's one screen. Android would otherwise build a new one each time the phone is turned.
/// </summary>
[Activity(Label = "Excise", MainLauncher = true, Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
internal sealed class MainActivity : AvaloniaMainActivity;
