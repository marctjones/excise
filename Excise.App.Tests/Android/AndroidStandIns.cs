// Stand-ins for the part of Android that Excise.Android calls, so that its files compile and run here (#2820).
// The app's own build checks the same calls against the real Android. These do what Android's documentation
// says of the calls, and only as far as the tests need it.

using System.Xml.Linq;
using Android.Content;

#pragma warning disable CA1711 // Android's names

namespace Android.App
{
    internal sealed class Activity : Context;

    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class MetaDataAttribute(string name) : Attribute
    {
        public string Name => name;
        public string? Resource { get; set; }
    }
}

namespace Android.OS
{
    internal sealed class Bundle;

    internal interface IParcelable;

    internal static class Process
    {
        internal static int MyPid() => 1;
        internal static int MyUid() => 2;
    }

    internal sealed class CancellationSignal
    {
        public bool IsCanceled { get; set; }
    }

    internal sealed class FileDescriptor(Action sync)
    {
        internal void Sync() => sync();
    }

    /// <summary>An open file, or the end of a pipe. Its size is -1 where it has none.</summary>
    internal sealed class ParcelFileDescriptor(Stream stream, Action sync, long? size = null) : IDisposable
    {
        internal Stream Stream => stream;
        public FileDescriptor? FileDescriptor { get; } = new(sync);
        public long StatSize => size ?? stream.Length;
        public void Dispose() => stream.Dispose();

        internal sealed class AutoCloseOutputStream(ParcelFileDescriptor file) : Java.IO.OutputStream(file.Stream);
    }
}

namespace Android.Runtime
{
    internal sealed class OutputStreamInvoker(Java.IO.OutputStream output) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Stream.Flush();
        public override void Write(byte[] buffer, int offset, int count) => output.Stream.Write(buffer, offset, count);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                output.Dispose();
            base.Dispose(disposing);
        }
    }
}

namespace Android.Print
{
    using Android.OS;

    internal sealed class PrintAttributes;

    internal enum PrintContentType { Unknown = -1, Document = 0 }

    internal sealed class PageRange
    {
        internal static PageRange? AllPages { get; } = new();
    }

    internal sealed record PrintDocumentInfo(string Name, PrintContentType Type, int Pages)
    {
        internal sealed class Builder(string name) : IDisposable
        {
            private PrintContentType _type = PrintContentType.Unknown;
            private int _pages = -1;

            internal Builder SetContentType(PrintContentType type) { _type = type; return this; }
            internal Builder SetPageCount(int pages) { _pages = pages; return this; }
            internal PrintDocumentInfo Build() => new(name, _type, _pages);
            public void Dispose() { }
        }
    }

    internal abstract class PrintDocumentAdapter : IDisposable
    {
        public abstract void OnLayout(PrintAttributes? oldAttributes, PrintAttributes? newAttributes,
            CancellationSignal? cancellationSignal, LayoutResultCallback? callback, Bundle? extras);

        public abstract void OnWrite(PageRange[]? pages, ParcelFileDescriptor? destination,
            CancellationSignal? cancellationSignal, WriteResultCallback? callback);

        public virtual void OnFinish() { }

        public void Dispose() { }

        internal sealed class LayoutResultCallback
        {
            internal List<(PrintDocumentInfo Info, bool Changed)> Finished { get; } = [];
            public void OnLayoutFinished(PrintDocumentInfo info, bool changed) => Finished.Add((info, changed));
        }

        /// <summary>Android's dialog waits for one of these, and it may come only once.</summary>
        internal sealed class WriteResultCallback
        {
            private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal Task<string> Answer => _answer.Task;
            internal PageRange[]? Pages { get; private set; }

            public void OnWriteFinished(PageRange[] pages) { Pages = pages; _answer.SetResult("finished"); }
            public void OnWriteCancelled() => _answer.SetResult("cancelled");
            public void OnWriteFailed(string? error) => _answer.SetResult("failed" + error);
        }
    }

    internal sealed class PrintJob : IDisposable
    {
        public bool IsCancelled { get; set; }
        public void Dispose() { }
    }

    internal sealed class PrintManager
    {
        private readonly TaskCompletionSource<PrintDocumentAdapter> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal PrintJob Job { get; } = new();
        internal string? Title { get; private set; }

        /// <summary>What the dialog asks for the pages, once it is open.</summary>
        internal Task<PrintDocumentAdapter> Dialog => _opened.Task;

        public PrintJob? Print(string title, PrintDocumentAdapter pages, PrintAttributes? attributes)
        {
            Title = title;
            _opened.SetResult(pages);
            return Job;
        }
    }
}

namespace Android.Net
{
    internal sealed record Uri(string Address) : Android.OS.IParcelable, IDisposable
    {
        // One for each address, or the analyzers take every caller in the shipped code for its owner.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Uri> Parsed = new();

        internal static Uri? Parse(string address) => Parsed.GetOrAdd(address, static text => new Uri(text));
        public override string ToString() => Address;
        public void Dispose() { }
    }
}

namespace Android.Database
{
    internal sealed class Cursor(string column, string? value) : IDisposable
    {
        internal bool MoveToFirst() => true;
        internal int GetColumnIndex(string name) => name == column && value != null ? 0 : -1;
        internal string? GetString(int index) => value;
        public void Dispose() { }
    }
}

namespace Android.Provider
{
    using AndroidUri = Android.Net.Uri;

    internal static class IOpenableColumns
    {
        internal const string DisplayName = "_display_name";
    }

    [Flags]
    internal enum DocumentContractFlags { SupportsWrite = 2, SupportsDelete = 4 }

    internal static class DocumentsContract
    {
        internal static class Document
        {
            internal const string ColumnFlags = "flags";
        }

        internal static bool IsDocumentUri(Context context, AndroidUri uri) => context.ContentResolver!.Documents[uri.Address].IsDocument;

        internal static bool DeleteDocument(ContentResolver resolver, AndroidUri uri) => resolver.Documents.Remove(uri.Address);
    }
}

namespace Android.Content.PM
{
    internal enum Permission { Denied = -1, Granted = 0 }
}

namespace Android.Content
{
    using Android.Content.PM;
    using Android.Database;
    using Android.OS;
    using AndroidUri = Android.Net.Uri;
using Excise.TestSupport;

    [Flags]
    public enum ActivityFlags { GrantReadUriPermission = 1, GrantWriteUriPermission = 2, NewTask = 0x10000000 }

    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class ContentProviderAttribute(string[] authorities) : Attribute
    {
        public string[] Authorities => authorities;
        public bool Exported { get; set; }
        public bool GrantUriPermissions { get; set; }
    }

    internal class Context
    {
        internal const string PrintService = "print";

        internal Android.Print.PrintManager? Printing { get; init; }
        internal List<Intent> Started { get; } = [];

        public ContentResolver? ContentResolver { get; } = new();
        public Java.IO.File? CacheDir { get; init; }

        public object? GetSystemService(string name) => name == PrintService ? Printing : null;
        public void StartActivity(Intent intent) => Started.Add(intent);
        public Permission CheckUriPermission(AndroidUri uri, int pid, int uid, ActivityFlags access) =>
            ContentResolver!.Documents[uri.Address].Allowed.HasFlag(access) ? Permission.Granted : Permission.Denied;
    }

    /// <summary>A document that another app keeps.</summary>
    internal sealed class KeptDocument
    {
        internal string? Name { get; init; }
        internal byte[] Content { get; set; } = [];
        internal ActivityFlags Allowed { get; init; }
        internal ActivityFlags Lasting { get; init; }
        internal ActivityFlags Taken { get; set; }
        internal bool IsDocument { get; init; } = true;
        internal string? Flags { get; init; }

        /// <summary>The app takes no more than this of what is written, and says nothing.</summary>
        internal int Room { get; init; } = int.MaxValue;
        internal bool IsPipe { get; init; }
        internal bool WasSynced { get; set; }
    }

    internal sealed class ContentResolver
    {
        internal Dictionary<string, KeptDocument> Documents { get; } = [];

        public Cursor? Query(AndroidUri uri, string[] columns, string? selection, string[]? arguments, string? order)
        {
            var document = Documents[uri.Address];
            var column = columns.Single();
            return new Cursor(column, column == "flags" ? document.Flags : document.Name);
        }

        public Stream? OpenInputStream(AndroidUri uri) => new MemoryStream(Documents[uri.Address].Content);

        public ParcelFileDescriptor? OpenFileDescriptor(AndroidUri uri, string mode)
        {
            var document = Documents[uri.Address];
            if (mode == "r")
                return new ParcelFileDescriptor(new MemoryStream(document.Content), () => { }, document.IsPipe ? -1 : null);
            if (!document.Allowed.HasFlag(ActivityFlags.GrantWriteUriPermission))
                throw new Java.Lang.SecurityException();
            var before = mode.Contains('t') ? [] : document.Content;
            document.Content = before;
            return new ParcelFileDescriptor(new Written(written =>
                document.Content = [.. written.Take(document.Room), .. before.Skip(written.Length)]),
                () =>
                {
                    if (document.IsPipe)
                        throw new Java.IO.SyncFailedException();
                    document.WasSynced = true;
                });
        }

        public void TakePersistableUriPermission(AndroidUri uri, ActivityFlags access)
        {
            var document = Documents[uri.Address];
            if ((document.Lasting & access) != access)
                throw new Java.Lang.SecurityException();
            document.Taken |= access;
        }

        public void ReleasePersistableUriPermission(AndroidUri uri, ActivityFlags access)
        {
            if (!Documents.TryGetValue(uri.Address, out var document) || document.Taken == 0)
                throw new Java.Lang.SecurityException();
            document.Taken &= ~access;
        }

        private sealed class Written(Action<byte[]> closed) : MemoryStream
        {
            private bool _closed;

            protected override void Dispose(bool disposing)
            {
                if (!_closed)
                    closed(ToArray());
                _closed = true;
                base.Dispose(disposing);
            }
        }
    }

    internal sealed record ClipData(AndroidUri Address)
    {
        internal static ClipData NewRawUri(string? label, AndroidUri address) => new(address);
    }

    internal sealed record ComponentName(Context Owner, Java.Lang.Class Class) : IParcelable, IDisposable
    {
        public void Dispose() { }
    }

    internal sealed class Intent(string action) : IDisposable
    {
        internal const string ActionSend = "send", ActionChooser = "chooser",
            ExtraStream = "stream", ExtraIntent = "intent", ExtraExcludeComponents = "exclude";

        internal string Action => action;
        internal string? Type { get; private set; }
        internal ActivityFlags Flags { get; private set; }
        internal Dictionary<string, object> Extras { get; } = [];
        public ClipData? ClipData { get; set; }

        public Intent SetType(string type) { Type = type; return this; }
        public Intent AddFlags(ActivityFlags flags) { Flags |= flags; return this; }
        public Intent PutExtra(string name, IParcelable value) { Extras[name] = value; return this; }
        public Intent PutExtra(string name, IParcelable[] value) { Extras[name] = value; return this; }
        public void Dispose() { }

        public static Intent? CreateChooser(Intent target, string? title)
        {
            var chooser = new Intent(ActionChooser);
            chooser.Extras[ExtraIntent] = target;
            return chooser;
        }
    }
}

namespace AndroidX.Core.Content
{
    /// <summary>Gives out only files in the folders that Resources/xml/shared_files.xml names, as Android's does.</summary>
    internal class FileProvider
    {
        internal static Android.Net.Uri? GetUriForFile(Context context, string authority, Java.IO.File file)
        {
            var folders = XDocument.Load(TestRepoLayout.FindFileInLocalCheckout("Excise.Android", "Resources", "xml", "shared_files.xml")!);
            foreach (var folder in folders.Root!.Elements("cache-path"))
            {
                var root = Path.GetFullPath(Path.Combine(context.CacheDir!.AbsolutePath, (string)folder.Attribute("path")!));
                if (Path.GetFullPath(file.AbsolutePath).StartsWith(root, StringComparison.Ordinal))
                    return new($"content://{authority}/{(string)folder.Attribute("name")!}/{file.AbsolutePath[root.Length..]}");
            }
            throw new ArgumentException("Failed to find configured root that contains " + file.AbsolutePath);
        }
    }
}

namespace Java.Lang
{
    internal sealed record Class(Type Type)
    {
        internal static Class FromType(Type type) => new(type);
    }

    internal class Exception : System.Exception;

    internal sealed class SecurityException : Exception;
}

namespace Java.IO
{
    internal sealed class File(string path) : IDisposable
    {
        public string AbsolutePath => path;
        public void Dispose() { }
    }

    internal class OutputStream(Stream stream) : IDisposable
    {
        internal Stream Stream => stream;
        public void Dispose() => stream.Dispose();
    }

    internal class IOException : Java.Lang.Exception;

    internal sealed class SyncFailedException : IOException;
}

namespace Excise.Android
{
    /// <summary>The app's screen, in Excise.Android/Program.cs, of which only the name is used.</summary>
    internal sealed class MainActivity;
}
