using Excise.Core.IO;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Excise.App.Services;

/// <summary>What <c>signatures.json</c> holds (#2587).</summary>
internal sealed class SignatureFile
{
    public List<StoredSignature> Signatures { get; set; } = [];
}

/// <summary>One saved signature picture; its pixels are in <c>&lt;Id&gt;.png</c>.</summary>
internal sealed record StoredSignature
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public bool IsInitials { get; init; }

    /// <summary>The one Place My Signature, or Place My Initials, uses.</summary>
    public bool IsUsual { get; init; }

    /// <summary>The width it was last placed at, in points; 0 before the first time.</summary>
    public double LastWidth { get; init; }
}

/// <summary>
/// The user's saved signature pictures (#2587): a folder in their own account with one transparent
/// PNG each and a list. Read on first use, never at launch. Not encrypted: the folder is closed to
/// other accounts (0700), and on Windows it is in the local, not the roaming, profile.
/// </summary>
/// <remarks>Failures are logged and reported as false or null; a damaged list is set aside and made again from the pictures.</remarks>
internal sealed class SignatureStore(ILogger<SignatureStore> logger)
{
    private static readonly object StoreLock = new();

    private static string Folder => AppPaths.SignaturesDir;
    private static string ListPath => Path.Combine(Folder, "signatures.json");
    private static string PicturePath(Guid id) => Path.Combine(Folder, $"{id:N}.png");

    public IReadOnlyList<StoredSignature> List()
    {
        lock (StoreLock)
            return Try(Read, "read the saved signatures") ?? [];
    }

    /// <summary>The one to place without asking, or null when none is saved.</summary>
    public StoredSignature? Usual(bool initials)
    {
        var ofKind = List().Where(s => s.IsInitials == initials).ToList();
        return ofKind.FirstOrDefault(s => s.IsUsual) ?? ofKind.FirstOrDefault();
    }

    /// <summary>The picture, or null when it is gone or damaged.</summary>
    public DecodedStampImage? LoadPicture(Guid id) =>
        Try(() => File.Exists(PicturePath(id)) && ImageStampDecoder.TryDecode(PicturePath(id), out var image) ? image : null,
            "read a saved signature");

    /// <summary>Save a picture. The first of its kind becomes the usual one. Null when it could not be written.</summary>
    public StoredSignature? Add(DecodedStampImage picture, string name, bool initials)
    {
        StoredSignature? added = null;
        var saved = Change(signatures =>
        {
            added = new StoredSignature
            {
                Id = Guid.NewGuid(),
                Name = Unused(name, signatures),
                IsInitials = initials,
                IsUsual = !signatures.Any(s => s.IsInitials == initials && s.IsUsual),
            };
            var png = SignaturePictures.ToPng(picture);
            AtomicFileReplace.Write(PicturePath(added.Id), stream => stream.Write(png));
            signatures.Add(added);
        });
        return saved ? added : null;
    }

    public bool Rename(Guid id, string name) => Update(id, s => s with { Name = name });

    public bool SetLastWidth(Guid id, double width) => Update(id, s => s with { LastWidth = width });

    public bool MakeUsual(Guid id) => Change(signatures =>
    {
        if (signatures.Find(s => s.Id == id) is not { } chosen)
            return;
        for (var i = 0; i < signatures.Count; i++)
        {
            if (signatures[i].IsInitials == chosen.IsInitials)
                signatures[i] = signatures[i] with { IsUsual = signatures[i].Id == id };
        }
    });

    /// <summary>Remove a signature and its picture file. Another of its kind becomes the usual one if it was.</summary>
    public bool Delete(Guid id) => Change(signatures =>
    {
        // The picture first: one that cannot be deleted must stay in the list, where it can be seen.
        File.Delete(PicturePath(id));
        if (signatures.Find(s => s.Id == id) is not { } removed)
            return;
        signatures.Remove(removed);
        var next = signatures.FindIndex(s => s.IsInitials == removed.IsInitials);
        if (removed.IsUsual && next >= 0)
            signatures[next] = signatures[next] with { IsUsual = true };
    });

    private bool Update(Guid id, Func<StoredSignature, StoredSignature> change) => Change(signatures =>
    {
        var index = signatures.FindIndex(s => s.Id == id);
        if (index >= 0)
            signatures[index] = change(signatures[index]);
    });

    private bool Change(Action<List<StoredSignature>> change)
    {
        lock (StoreLock)
        {
            return Try(() =>
            {
                CreateFolder();
                var signatures = Read();
                change(signatures);
                var file = new SignatureFile { Signatures = signatures };
                AtomicFileReplace.Write(ListPath, stream =>
                    JsonSerializer.Serialize(stream, file, ExciseJsonContext.Default.SignatureFile));
                return true;
            }, "save the signatures");
        }
    }

    private List<StoredSignature> Read()
    {
        if (!File.Exists(ListPath))
            return [];
        try
        {
            using var stream = File.OpenRead(ListPath);
            return JsonSerializer.Deserialize(stream, ExciseJsonContext.Default.SignatureFile)?.Signatures ?? [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "The list of signatures is damaged; making it again from the pictures");
            File.Move(ListPath, ListPath + ".damaged", overwrite: true);
            // Left out of the list, a picture would stay in the folder with nothing to delete it.
            var found = new List<StoredSignature>();
            foreach (var path in Directory.EnumerateFiles(Folder, "*.png").Order(StringComparer.Ordinal))
            {
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                    found.Add(new StoredSignature { Id = id, Name = Unused("Signature", found), IsUsual = found.Count == 0 });
            }
            return found;
        }
    }

    private static void CreateFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Folder);
            return;
        }
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(Folder, ownerOnly);
        // Also when it was there already, or the process's umask changed the mode.
        File.SetUnixFileMode(Folder, ownerOnly);
    }

    private static string Unused(string name, List<StoredSignature> signatures)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Signature" : name.Trim();
        var candidate = name;
        for (var number = 2; signatures.Any(s => s.Name == candidate); number++)
            candidate = $"{name} {number}";
        return candidate;
    }

    private T? Try<T>(Func<T> action, string what)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not {What}", what);
            return default;
        }
    }
}
