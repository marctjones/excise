using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Assistant;

/// <summary>
/// The API key in the user's login keychain, through the calls .NET itself uses for certificates there.
/// Apple calls them old; the newer ones want an app signed with a developer account.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacKeychain(string service = "Excise") : ISecretStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Account = "Claude API key";
    private const int NotFound = -25300;

    private readonly byte[] _service = Encoding.UTF8.GetBytes(service);
    private readonly byte[] _account = Encoding.UTF8.GetBytes(Account);

    public string? PlaceName => Strings.YourMacsKeychain;

    public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.Run(Read, cancellationToken);

    public Task SaveAsync(string secret, CancellationToken cancellationToken) => Task.Run(() => Save(secret), cancellationToken);

    public Task DeleteAsync(CancellationToken cancellationToken) => Task.Run(Delete, cancellationToken);

    private string? Read()
    {
        void* data;
        uint length;
        var status = SecKeychainFindGenericPassword(
            0, (uint)_service.Length, _service, (uint)_account.Length, _account, &length, &data, null);
        if (status == NotFound)
            return null;
        Check(status, Strings.KeychainCouldNotRead);
        try
        {
            return Encoding.UTF8.GetString((byte*)data, (int)length);
        }
        finally
        {
            _ = SecKeychainItemFreeContent(0, data);
        }
    }

    private void Save(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        var item = Find();
        if (item == 0)
        {
            Check(SecKeychainAddGenericPassword(
                0, (uint)_service.Length, _service, (uint)_account.Length, _account, (uint)bytes.Length, bytes, 0), Strings.KeychainCouldNotSave);
            return;
        }
        try
        {
            Check(SecKeychainItemModifyAttributesAndData(item, 0, (uint)bytes.Length, bytes), Strings.KeychainCouldNotSave);
        }
        finally
        {
            CFRelease(item);
        }
    }

    private void Delete()
    {
        var item = Find();
        if (item == 0)
            return;
        try
        {
            Check(SecKeychainItemDelete(item), Strings.KeychainCouldNotDelete);
        }
        finally
        {
            CFRelease(item);
        }
    }

    /// <summary>The saved item, for the caller to release, or 0.</summary>
    private nint Find()
    {
        nint item;
        var status = SecKeychainFindGenericPassword(
            0, (uint)_service.Length, _service, (uint)_account.Length, _account, null, null, &item);
        if (status == NotFound)
            return 0;
        Check(status, Strings.KeychainCouldNotFind);
        return item;
    }

    private static void Check(int status, string message)
    {
        if (status != 0)
            throw new IOException(UiText.Format(message, status));
    }

    [LibraryImport(Security)]
    private static partial int SecKeychainFindGenericPassword(
        nint keychain, uint serviceLength, byte[] service, uint accountLength, byte[] account, uint* length, void** data, nint* item);

    [LibraryImport(Security)]
    private static partial int SecKeychainAddGenericPassword(
        nint keychain, uint serviceLength, byte[] service, uint accountLength, byte[] account, uint length, byte[] data, nint item);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(nint item, nint attributes, uint length, byte[] data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(nint item);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(nint attributes, void* data);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint item);
}
