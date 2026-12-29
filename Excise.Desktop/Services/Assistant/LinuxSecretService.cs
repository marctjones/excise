using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Excise.App.Services.Assistant;

/// <summary>
/// The API key in the desktop's keyring, over <c>org.freedesktop.secrets</c>: GNOME Keyring, KWallet or
/// KeePassXC. The key crosses only the user's own session bus.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxSecretService(string label = "Excise: Claude API key", string? address = null) : ISecretStore
{
    private const string Service = "org.freedesktop.secrets";
    private const string ServicePath = "/org/freedesktop/secrets";
    private const string ServiceInterface = "org.freedesktop.Secret.Service";
    private const string ItemInterface = "org.freedesktop.Secret.Item";
    private const string PromptInterface = "org.freedesktop.Secret.Prompt";
    private const string DefaultCollection = "/org/freedesktop/secrets/aliases/default";
    private const string Nothing = "/";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);

    public string? PlaceName => Strings.YourDesktopsKeyring;

    private KeyValuePair<string, string>[] Attributes => [new("application", "excise"), new("key", label)];

    public Task<string?> ReadAsync(CancellationToken cancellationToken) => WithServiceAsync(async connection =>
    {
        if (await FindAsync(connection, cancellationToken).ConfigureAwait(false) is not [var item, ..])
            return null;
        await UnlockAsync(connection, item, cancellationToken).ConfigureAwait(false);
        var session = await OpenSessionAsync(connection).ConfigureAwait(false);
        return await connection.CallMethodAsync(
            Call(connection, item, ItemInterface, "GetSecret", "o", (ref MessageWriter w) => w.WriteObjectPath(session)),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                reader.AlignStruct();
                reader.ReadObjectPathAsString();
                reader.ReadArrayOfByte();
                return Encoding.UTF8.GetString(reader.ReadArrayOfByte());
            }).ConfigureAwait(false);
    }, cancellationToken);

    public Task SaveAsync(string secret, CancellationToken cancellationToken) => WithServiceAsync(async connection =>
    {
        await UnlockAsync(connection, DefaultCollection, cancellationToken).ConfigureAwait(false);
        var session = await OpenSessionAsync(connection).ConfigureAwait(false);
        var prompt = await connection.CallMethodAsync(
            Call(connection, DefaultCollection, "org.freedesktop.Secret.Collection", "CreateItem", "a{sv}(oayays)b", (ref MessageWriter w) =>
            {
                w.WriteDictionary(new KeyValuePair<string, VariantValue>[]
                {
                    new($"{ItemInterface}.Label", label),
                    new($"{ItemInterface}.Attributes", new Dict<string, string>(new Dictionary<string, string>(Attributes))),
                });
                w.WriteStructureStart();
                w.WriteObjectPath(session);
                w.WriteArray(Array.Empty<byte>());
                w.WriteArray(Encoding.UTF8.GetBytes(secret));
                w.WriteString("text/plain");
                w.WriteBool(true); // over the earlier key
            }),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadObjectPathAsString();
                return reader.ReadObjectPathAsString();
            }).ConfigureAwait(false);
        await PromptAsync(connection, prompt, cancellationToken).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    public Task DeleteAsync(CancellationToken cancellationToken) => WithServiceAsync(async connection =>
    {
        foreach (var item in await FindAsync(connection, cancellationToken).ConfigureAwait(false))
        {
            var prompt = await connection.CallMethodAsync(
                Call(connection, item, ItemInterface, "Delete"), ReadPath).ConfigureAwait(false);
            await PromptAsync(connection, prompt, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }, cancellationToken);

    private async Task<T> WithServiceAsync<T>(Func<DBusConnection, Task<T>> use, CancellationToken cancellationToken)
    {
        if ((address ?? DBusAddress.Session) is not { Length: > 0 } bus)
            throw NoKeyring(null);
        try
        {
            using var connection = new DBusConnection(bus);
            await connection.ConnectAsync().AsTask().WaitAsync(StartTimeout, cancellationToken).ConfigureAwait(false);
            return await use(connection).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException)
        {
            throw NoKeyring(ex);
        }
    }

    private static IOException NoKeyring(Exception? inner) => new(Strings.TheDesktopsKeyringDidNotAnswer, inner);

    /// <summary>The saved items, locked or not.</summary>
    private async Task<string[]> FindAsync(DBusConnection connection, CancellationToken cancellationToken) =>
        await connection.CallMethodAsync(
            Call(connection, ServicePath, ServiceInterface, "SearchItems", "a{ss}", (ref MessageWriter w) =>
            {
                var dictionary = w.WriteDictionaryStart();
                foreach (var (name, value) in Attributes)
                {
                    w.WriteDictionaryEntryStart();
                    w.WriteString(name);
                    w.WriteString(value);
                }
                w.WriteDictionaryEnd(dictionary);
            }),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                var unlocked = reader.ReadArrayOfObjectPath();
                var locked = reader.ReadArrayOfObjectPath();
                return Array.ConvertAll<ObjectPath, string>([.. unlocked, .. locked], p => p.ToString());
            }).WaitAsync(StartTimeout, cancellationToken).ConfigureAwait(false);

    private static async Task UnlockAsync(DBusConnection connection, string path, CancellationToken cancellationToken)
    {
        var prompt = await connection.CallMethodAsync(
            Call(connection, ServicePath, ServiceInterface, "Unlock", "ao", (ref MessageWriter w) => w.WriteArray(new ObjectPath[] { path })),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadArrayOfObjectPath();
                return reader.ReadObjectPathAsString();
            }).WaitAsync(StartTimeout, cancellationToken).ConfigureAwait(false);
        await PromptAsync(connection, prompt, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>"plain" leaves the key unencrypted on the bus, which only this user's programs can reach.</summary>
    private static Task<string> OpenSessionAsync(DBusConnection connection) => connection.CallMethodAsync(
        Call(connection, ServicePath, ServiceInterface, "OpenSession", "sv", (ref MessageWriter w) =>
        {
            w.WriteString("plain");
            w.WriteVariant(VariantValue.String(string.Empty));
        }),
        static (Message message, object? _) =>
        {
            var reader = message.GetBodyReader();
            reader.ReadVariantValue();
            return reader.ReadObjectPathAsString();
        });

    /// <summary>Let the keyring ask the user, for as long as that takes.</summary>
    private static async Task PromptAsync(DBusConnection connection, string prompt, CancellationToken cancellationToken)
    {
        if (prompt == Nothing)
            return;
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = await connection.WatchSignalAsync(
            Service, prompt, PromptInterface, "Completed",
            static (Message message, object? _) => message.GetBodyReader().ReadBool(),
            (Notification<bool> dismissed) =>
            {
                if (dismissed.HasValue)
                    answer.TrySetResult(!dismissed.Value);
                else
                    answer.TrySetException(dismissed.Exception ?? new IOException("The desktop's keyring went away."));
            },
            flags: ObserverFlags.EmitOnConnectionFailed | ObserverFlags.EmitOnReaderFailed | ObserverFlags.EmitOnOwnerChanged,
            emitOnCapturedContext: false).ConfigureAwait(false);
        await connection.CallMethodAsync(
            Call(connection, prompt, PromptInterface, "Prompt", "s", (ref MessageWriter w) => w.WriteString(string.Empty))).ConfigureAwait(false);
        if (!await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false))
            throw new IOException("The desktop's keyring stayed locked.");
    }

    private delegate void WriteBody(ref MessageWriter writer);

    private static MessageBuffer Call(
        DBusConnection connection, string path, string @interface, string member, string? signature = null, WriteBody? body = null)
    {
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Service, path, @interface, member, signature);
            body?.Invoke(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private static string ReadPath(Message message, object? state) => message.GetBodyReader().ReadObjectPathAsString();
}
