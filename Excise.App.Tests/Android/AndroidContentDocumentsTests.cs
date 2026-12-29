using System.Reflection;
using System.Text;
using Android.App;
using Android.Content;
using AwesomeAssertions;
using Excise.Android;
using Excise.App.SingleView;
using Microsoft.Extensions.Logging.Abstractions;
using AndroidUri = Android.Net.Uri;

namespace Excise.App.Tests.Unit;

/// <summary>Other apps' documents on Android, and sharing with them (#2820): the shipped code, with a stand-in for Android.</summary>
public sealed class AndroidContentDocumentsTests : IDisposable
{
    private const string Address = "content://files/document/7";
    private const ActivityFlags Read = ActivityFlags.GrantReadUriPermission;
    private const ActivityFlags Change = ActivityFlags.GrantWriteUriPermission;

    private readonly string _cache = Directory.CreateTempSubdirectory("excise-android-").FullName;
    private readonly Context _android;
    private readonly AndroidContentDocuments _documents;

    public AndroidContentDocumentsTests()
    {
        _android = new Context { CacheDir = new Java.IO.File(_cache) };
        _documents = new AndroidContentDocuments(_android);
    }

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Theory]
    [InlineData("Lease.pdf", "Lease.pdf")]
    [InlineData("", "Document.pdf")]
    [InlineData(null, "Document.pdf")]
    public void ADocumentWithoutAName_GetsOne(string? name, string expected)
    {
        Keep(new KeptDocument { Name = name });

        _documents.NameOf(Address).Should().Be(expected);
    }

    [Theory]
    [InlineData(Read | Change, true, "2", true)]
    [InlineData(Read | Change, true, "6", true)]
    [InlineData(Read | Change, true, "4", false)] // it can be deleted, not changed
    [InlineData(Read | Change, true, null, false)]
    [InlineData(Read, true, "2", false)]
    [InlineData(Read | Change, false, null, true)] // a plain address has no flags to ask for
    public void ADocumentCanBeWritten_WhenExciseMayAndTheDocumentCan(ActivityFlags allowed, bool isDocument, string? flags, bool expected)
    {
        Keep(new KeptDocument { Allowed = allowed, IsDocument = isDocument, Flags = flags });

        _documents.CanWrite(Address).Should().Be(expected);
    }

    [Theory]
    [InlineData(Read | Change, true)]
    [InlineData(Read, true)]
    [InlineData((ActivityFlags)0, false)] // mail apps let a document be read once
    public void Keep_TakesAllThatLasts_AndForgetGivesItBack(ActivityFlags lasting, bool kept)
    {
        var document = Keep(new KeptDocument { Lasting = lasting });

        _documents.Keep(Address).Should().Be(kept);
        document.Taken.Should().Be(lasting);

        _documents.Forget(Address); // and does not fail where Android has nothing to take back
        document.Taken.Should().Be(default(ActivityFlags));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a pipe can't be synced and has no size
    public void AShorterDocument_ReplacesTheLongerOneWhole(bool pipe)
    {
        var document = Keep(new KeptDocument { Content = "the old and longer text"u8.ToArray(), Allowed = Read | Change, IsPipe = pipe });
        var opened = 0;

        _documents.Write(Address, new MemoryStream("new"u8.ToArray()), () => opened++);

        Encoding.ASCII.GetString(document.Content).Should().Be("new");
        opened.Should().Be(1);
        document.WasSynced.Should().Be(!pipe);
        using var read = new StreamReader(_documents.OpenRead(Address));
        read.ReadToEnd().Should().Be("new");
    }

    [Fact]
    public void AWriteThatWasCutShort_IsAnError()
    {
        Keep(new KeptDocument { Allowed = Read | Change, Room = 2 });

        var write = () => _documents.Write(Address, new MemoryStream("new"u8.ToArray()), () => { });

        write.Should().Throw<IOException>().WithMessage("*not completely written*");
    }

    [Fact]
    public void AWriteThatIsRefused_NeverSaysThatTheDocumentWasOpened()
    {
        var document = Keep(new KeptDocument { Content = "old"u8.ToArray(), Allowed = Read });
        var opened = false;

        var write = () => _documents.Write(Address, new MemoryStream("new"u8.ToArray()), () => opened = true);

        write.Should().Throw<Java.Lang.SecurityException>();
        opened.Should().BeFalse();
        Encoding.ASCII.GetString(document.Content).Should().Be("old");
    }

    [Theory]
    [InlineData("", true, false, true)]
    [InlineData("text", true, false, false)]
    [InlineData("", false, false, false)] // not a document that can be deleted
    [InlineData("", true, true, false)] // its size is not known
    public void OnlyAnEmptyDocument_IsDeleted(string content, bool isDocument, bool pipe, bool deleted)
    {
        Keep(new KeptDocument { Content = Encoding.ASCII.GetBytes(content), IsDocument = isDocument, IsPipe = pipe });

        _documents.DeleteIfEmpty(Address);

        _android.ContentResolver!.Documents.ContainsKey(Address).Should().Be(!deleted);
    }

    [Fact]
    public void ASharedCopy_GoesToTheAppThatIsPicked_ToReadOnly()
    {
        var copies = new SharedCopies(_documents, NullLogger<SharedCopies>.Instance);
        var path = copies.NewPath("Lease.pdf");
        File.WriteAllText(path, "text");

        copies.Share(path);

        var chooser = _android.Started.Should().ContainSingle().Subject;
        chooser.Action.Should().Be(Intent.ActionChooser);
        chooser.Flags.Should().Be(ActivityFlags.NewTask);
        chooser.Extras[Intent.ExtraExcludeComponents].Should().BeEquivalentTo(
            new[] { new ComponentName(_android, new Java.Lang.Class(typeof(MainActivity))) }, "Excise has the document already");

        var send = chooser.Extras[Intent.ExtraIntent].Should().BeOfType<Intent>().Subject;
        var folder = Path.GetFileName(Path.GetDirectoryName(path));
        var address = new AndroidUri($"content://{SharedFiles.Authority}/shared/{folder}/Lease.pdf");
        send.Action.Should().Be(Intent.ActionSend);
        send.Type.Should().Be("application/pdf");
        send.Flags.Should().Be(Read);
        send.Extras[Intent.ExtraStream].Should().Be(address);
        send.ClipData.Should().Be(new ClipData(address));
    }

    [Fact]
    public void AFileOutsideTheSharedFolder_CannotBeShared()
    {
        var share = () => _documents.Share(Path.Combine(_cache, "opened", "Lease.pdf"));

        share.Should().Throw<ArgumentException>();
        _android.Started.Should().BeEmpty();
    }

    [Fact]
    public void NoAppCanAskForASharedFileUnasked()
    {
        var provider = typeof(SharedFiles).GetCustomAttribute<ContentProviderAttribute>()!;

        provider.Exported.Should().BeFalse();
        provider.GrantUriPermissions.Should().BeTrue("the app that is picked could not read it otherwise");
        provider.Authorities.Should().Equal(SharedFiles.Authority);
        typeof(SharedFiles).GetCustomAttribute<MetaDataAttribute>()!.Resource.Should().Be("@xml/shared_files");
    }

    private KeptDocument Keep(KeptDocument document) => _android.ContentResolver!.Documents[Address] = document;
}
