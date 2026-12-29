using System;
using System.IO;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using AndroidX.Core.Content;
using Excise.App.SingleView;
using AndroidUri = Android.Net.Uri;

namespace Excise.Android;

/// <summary>Android's documents, by their <c>content:</c> addresses (#2679).</summary>
internal sealed class AndroidContentDocuments(Context context) : IContentDocuments
{
    private const ActivityFlags Read = ActivityFlags.GrantReadUriPermission;
    private const ActivityFlags Change = ActivityFlags.GrantWriteUriPermission;

    private ContentResolver Resolver => context.ContentResolver!;

    public string NameOf(string address) =>
        Column(Parse(address), IOpenableColumns.DisplayName) is { Length: > 0 } name ? name : "Document.pdf";

    public bool CanWrite(string address)
    {
        var uri = Parse(address);
        if (context.CheckUriPermission(uri, Process.MyPid(), Process.MyUid(), Change) != Permission.Granted)
            return false;
        // The permission says that Excise may, and the flag says that the document can be.
        return !DocumentsContract.IsDocumentUri(context, uri)
            || (int.TryParse(Column(uri, DocumentsContract.Document.ColumnFlags), out var flags)
                && ((DocumentContractFlags)flags).HasFlag(DocumentContractFlags.SupportsWrite));
    }

    public bool Keep(string address) => TryKeep(address, Read | Change) || TryKeep(address, Read);

    public void Forget(string address)
    {
        try
        {
            Resolver.ReleasePersistableUriPermission(Parse(address), Read | Change);
        }
        catch (Java.Lang.SecurityException)
        {
            // Android had already taken it back.
        }
    }

    public Stream OpenRead(string address) =>
        Resolver.OpenInputStream(Parse(address)) ?? throw new IOException(Strings.TheDocumentCouldNotBeOpened2);

    public void Write(string address, Stream content, Action opened)
    {
        var uri = Parse(address);
        // "t" empties the document first; without it, the end of a longer one would stay.
        using (var file = Resolver.OpenFileDescriptor(uri, "wt") ?? throw new IOException(Strings.TheDocumentCouldNotBeOpened2))
        {
            opened();
            using var stream = new ParcelFileDescriptor.AutoCloseOutputStream(file);
            using var output = new OutputStreamInvoker(stream);
            content.CopyTo(output);
            output.Flush();
            try
            {
                file.FileDescriptor?.Sync();
            }
            catch (Java.IO.SyncFailedException)
            {
                // A pipe to the app that keeps the document. Closing it is all there is to do.
            }
        }

        if (SizeOf(uri) is { } size && size != content.Length)
            throw new IOException(Strings.TheDocumentWasNotCompletelyWritten);
    }

    public void DeleteIfEmpty(string address)
    {
        var uri = Parse(address);
        if (SizeOf(uri) == 0 && DocumentsContract.IsDocumentUri(context, uri))
            DocumentsContract.DeleteDocument(Resolver, uri);
    }

    public string ShareFolder => Path.Combine(context.CacheDir!.AbsolutePath, "shared");

    public void Share(string path)
    {
        using var file = new Java.IO.File(path);
        using var uri = FileProvider.GetUriForFile(context, SharedFiles.Authority, file)!;
        using var send = new Intent(Intent.ActionSend);
        send.SetType("application/pdf");
        send.PutExtra(Intent.ExtraStream, uri);
        // Android lets the app that is picked read what the clip holds, and the list show its name.
        send.ClipData = ClipData.NewRawUri((string?)null, uri);
        send.AddFlags(Read);
        using var choose = Intent.CreateChooser(send, (string?)null)!;
        using var self = new ComponentName(context, Java.Lang.Class.FromType(typeof(MainActivity)));
        choose.PutExtra(Intent.ExtraExcludeComponents, [self]); // Excise takes shared documents too, and has this one
        choose.AddFlags(ActivityFlags.NewTask); // this context is the application, not its screen
        context.StartActivity(choose);
    }

    private bool TryKeep(string address, ActivityFlags access)
    {
        try
        {
            Resolver.TakePersistableUriPermission(Parse(address), access);
            return true;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }

    /// <summary>The document's length, or null when the app that keeps it does not say.</summary>
    private long? SizeOf(AndroidUri uri)
    {
        using var file = Resolver.OpenFileDescriptor(uri, "r");
        return file?.StatSize is >= 0 and var size ? size : null;
    }

    private string? Column(AndroidUri uri, string name)
    {
        using var cursor = Resolver.Query(uri, [name], null, null, null);
        return cursor?.MoveToFirst() == true && cursor.GetColumnIndex(name) is >= 0 and var index
            ? cursor.GetString(index)
            : null;
    }

    private static AndroidUri Parse(string address) =>
        AndroidUri.Parse(address) ?? throw new IOException(Strings.TheDocumentHasNoUsableAddress);
}
