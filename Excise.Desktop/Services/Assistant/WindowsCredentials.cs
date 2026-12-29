using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Assistant;

/// <summary>The API key in Windows Credential Manager, for this user on this computer.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WindowsCredentials(string target = "Excise: Claude API key") : ISecretStore
{
    private const uint Generic = 1;
    private const uint PersistLocalMachine = 2;
    private const int NotFound = 1168;

    public string? PlaceName => Strings.WindowsCredentialManager;

    public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.Run(Read, cancellationToken);

    public Task SaveAsync(string secret, CancellationToken cancellationToken) => Task.Run(() => Save(secret), cancellationToken);

    public Task DeleteAsync(CancellationToken cancellationToken) => Task.Run(Delete, cancellationToken);

    private string? Read()
    {
        if (!CredRead(target, Generic, 0, out var credential))
            return Marshal.GetLastPInvokeError() is var error && error == NotFound ? null : throw Failure(Strings.WindowsCouldNotReadKey, error);
        try
        {
            return new string((char*)credential->Blob, 0, (int)credential->BlobSize / sizeof(char));
        }
        finally
        {
            CredFree(credential);
        }
    }

    private void Save(string secret)
    {
        fixed (char* name = target, user = "Excise", blob = secret)
        {
            var credential = new Credential
            {
                Type = Generic,
                TargetName = name,
                UserName = user,
                Blob = (byte*)blob,
                BlobSize = (uint)(secret.Length * sizeof(char)),
                Persist = PersistLocalMachine,
            };
            if (!CredWrite(&credential, 0))
                throw Failure(Strings.WindowsCouldNotSaveKey, Marshal.GetLastPInvokeError());
        }
    }

    private void Delete()
    {
        if (!CredDelete(target, Generic, 0) && Marshal.GetLastPInvokeError() is var error && error != NotFound)
            throw Failure(Strings.WindowsCouldNotDeleteKey, error);
    }

    private static IOException Failure(string message, int error) =>
        new(UiText.Format(message, Marshal.GetPInvokeErrorMessage(error)));

    /// <summary><c>CREDENTIALW</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public long LastWritten;
        public uint BlobSize;
        public byte* Blob;
        public uint Persist;
        public uint AttributeCount;
        public void* Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(Credential* credential);
}
