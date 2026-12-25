using Android.App;
using Android.Content;
using AndroidX.Core.Content;

namespace Excise.Android;

/// <summary>
/// Lets an app that the user picked read the one file shared with it (#2695). It reaches only the
/// folder in Resources/xml/shared_files.xml, and no app can ask it for anything unasked.
/// </summary>
[ContentProvider([Authority], Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/shared_files")]
internal sealed class SharedFiles : FileProvider
{
    internal const string Authority = "cl.skpt.excise.shared";
}
