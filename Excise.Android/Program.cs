using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Excise.App.Threading;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using AndroidUri = Android.Net.Uri;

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
        Excise.Xfa.XfaForms.Enable();
        InterfaceLanguages.Start(Excise.App.Models.WindowSettings.Load().Language);
        Excise.App.App.ContentDocuments = new AndroidContentDocuments(this);
        Excise.App.ViewModels.AboutWindowViewModel.LicenseSource = typeof(ExciseApplication).Assembly;
        Excise.Rendering.Fonts.BundledCjkFont.FindFile = CjkFontFile;
        Excise.App.App.CreatePrinter = loggers =>
            new AndroidDocumentPrinter(() => MainActivity.Current, loggers.CreateLogger<AndroidDocumentPrinter>());
        return base.CustomizeAppBuilder(builder)
            .AfterSetup(_ => RxSchedulers.MainThreadScheduler = AvaloniaDispatcherScheduler.Instance)
            .LogToTrace();
    }

    /// <summary>
    /// The font out of the package, which Skia can't read inside it. Only when a page first needs it. Android
    /// empties this folder when the app is updated.
    /// </summary>
    private string CjkFontFile()
    {
        var file = System.IO.Path.Combine(CodeCacheDir!.AbsolutePath, "NotoSansCJK-Regular.ttc");
        if (!System.IO.File.Exists(file))
        {
            using (var packed = Assets!.Open("fonts/NotoSansCJK-Regular.ttc"))
            using (var unpacked = System.IO.File.Create(file + ".part"))
                packed.CopyTo(unpacked);
            System.IO.File.Move(file + ".part", file);
        }
        return file;
    }
}

/// <summary>
/// The app's one screen. Android would otherwise build a new one each time the phone is turned.
/// Other apps can open their PDFs in it (#2679).
/// </summary>
[Activity(Label = "Excise", MainLauncher = true, Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    LaunchMode = LaunchMode.SingleTask, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden
        | ConfigChanges.Navigation | ConfigChanges.Touchscreen)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "content", DataMimeType = "application/pdf")]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "application/pdf")]
internal sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        // Android hands over the document that first started the app each time it builds the screen
        // again. The app has it already, perhaps with changes in it.
        if (savedInstanceState != null || Intent?.Flags.HasFlag(ActivityFlags.LaunchedFromHistory) == true)
            Intent = new Intent(Intent.ActionMain);
        else
            NameSharedDocument(Intent);
        base.OnCreate(savedInstanceState);
        Current = this;
    }

    protected override void OnNewIntent(Intent? intent)
    {
        NameSharedDocument(intent);
        base.OnNewIntent(intent);
    }

    /// <summary>
    /// What another app shares comes as an extra, and what it asks to open as the intent's own address, which is
    /// the only one Avalonia reads.
    /// </summary>
    private static void NameSharedDocument(Intent? intent)
    {
        if (intent?.Action == Intent.ActionSend && SharedDocument(intent) is { } address)
            intent.SetDataAndType(address, intent.Type);
    }

    private static AndroidUri? SharedDocument(Intent intent) => OperatingSystem.IsAndroidVersionAtLeast(33)
        ? intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(AndroidUri))) as AndroidUri
#pragma warning disable CA1422 // Android 12 has only this one
        : intent.GetParcelableExtra(Intent.ExtraStream) as AndroidUri;
#pragma warning restore CA1422

    /// <summary>
    /// The Back button, as Android handles it itself. Avalonia's view would take the press as Escape first, which
    /// closes the wrong thing, or, where the app ignores that Escape, keeps Android from ever calling Back.
    /// </summary>
    public override bool DispatchKeyEvent(KeyEvent? e) =>
        e is { KeyCode: Keycode.Back }
            ? e.Dispatch(this, Window?.DecorView.KeyDispatcherState, this)
            : base.DispatchKeyEvent(e);

    /// <summary>The screen, while there is one.</summary>
    internal static MainActivity? Current { get; private set; }

    protected override void OnDestroy()
    {
        if (Current == this)
            Current = null;
        base.OnDestroy();
    }
}
