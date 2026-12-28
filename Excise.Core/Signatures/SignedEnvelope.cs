using System;
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Cms;

namespace Excise.Core.Signatures;

/// <summary>A signed file cannot be opened. The message is written for the user.</summary>
internal sealed class SignedEnvelopeException : Exception
{
    internal SignedEnvelopeException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// A <c>.p7m</c> file: a CMS signature (RFC 5652, CAdES) with the document it signs inside, common in Italy.
/// Signing such a file again can put another envelope around it. The bytes are DER, BER, PEM or bare base64.
/// </summary>
internal static class SignedEnvelope
{
    internal const string Extension = ".p7m";

    /// <summary>The file is held in memory, in a few copies while it is read.</summary>
    internal const long LargestFile = 256L * 1024 * 1024;

    /// <summary>More envelopes than any honest file has.</summary>
    internal const int MostLayers = 10;

    // RFC 5083; BouncyCastle has no name for it.
    private static readonly DerObjectIdentifier AuthEnvelopedData = new("1.2.840.113549.1.9.16.1.23");

    internal static bool IsNamedLikeOne(string path) =>
        string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The name of the file inside: "contract.pdf" for "contract.pdf.p7m" and "contract.pdf.p7m.p7m".</summary>
    internal static string InnerPath(string path)
    {
        while (IsNamedLikeOne(path))
            path = path[..^Extension.Length];
        return path;
    }

    /// <summary>The document inside every envelope. The signatures are not checked here.</summary>
    /// <exception cref="SignedEnvelopeException">There is no document to be had, for the reason it gives.</exception>
    internal static byte[] ReadContent(string path) => ReadContent(ReadFile(path));

    /// <inheritdoc cref="ReadContent(string)"/>
    internal static byte[] ReadContent(byte[] file)
    {
        byte[]? content = null;
        foreach (var (_, inside) in Layers(file, CancellationToken.None))
            content = inside;
        return content!;
    }

    internal static byte[] ReadFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > LargestFile)
            throw new SignedEnvelopeException($"Signed files over {LargestFile / 1024 / 1024} MB can't be opened.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Each envelope from the outermost in, as its CMS object and what it holds. There is at least one.</summary>
    /// <exception cref="SignedEnvelopeException">An envelope holds no document, or there are too many.</exception>
    internal static IEnumerable<(byte[] Cms, byte[] Content)> Layers(byte[] file, CancellationToken cancellationToken)
    {
        var layer = Unwrap(file, isOutermost: true)!.Value;
        for (var count = 1; ; count++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return layer;
            if (Unwrap(layer.Content, isOutermost: false) is not { } next)
                yield break;
            if (count == MostLayers)
                throw new SignedEnvelopeException($"It has more than {MostLayers} signed files inside each other.");
            layer = next;
        }
    }

    /// <summary>One envelope opened; null when these bytes, from inside another one, are not an envelope.</summary>
    private static (byte[] Cms, byte[] Content)? Unwrap(byte[] bytes, bool isOutermost)
    {
        ContentInfo info;
        byte[] cms;
        try
        {
            if (Decode(bytes) is not { } binary || SignatureContentsReader.Read(binary) is not { IsValid: true } read)
                return isOutermost ? throw Damaged() : null;
            cms = read.CmsBytes;
            info = ContentInfo.GetInstance(Asn1Object.FromByteArray(cms));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidCastException or InvalidOperationException
            && ex is not SignedEnvelopeException)
        {
            return isOutermost ? throw Damaged(ex) : null;
        }

        var type = info.ContentType;
        if (type.On(new DerObjectIdentifier("1.2.840.113549.1.7")) || type.Equals(AuthEnvelopedData))
        {
            if (type.Equals(CmsObjectIdentifiers.EnvelopedData) || type.Equals(CmsObjectIdentifiers.EncryptedData)
                || type.Equals(CmsObjectIdentifiers.SignedAndEnvelopedData) || type.Equals(AuthEnvelopedData))
                throw new SignedEnvelopeException(
                    "It is an encrypted message. Open it in the mail program that has your certificate, and save the document from there.");
            if (type.Equals(CmsObjectIdentifiers.SignedData))
                return (cms, ReadSignedContent(cms));
        }
        return isOutermost ? throw Damaged() : null;
    }

    private static byte[] ReadSignedContent(byte[] cms)
    {
        try
        {
            var signedData = SignedData.GetInstance(ContentInfo.GetInstance(Asn1Object.FromByteArray(cms)).Content);
            return signedData.EncapContentInfo.Content switch
            {
                null => throw new SignedEnvelopeException("It holds only a signature. The document it belongs to is a separate file."),
                Asn1OctetString content => content.GetOctets(),
                _ => throw Damaged(),
            };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidCastException or InvalidOperationException
            && ex is not SignedEnvelopeException)
        {
            throw Damaged(ex);
        }
    }

    private static SignedEnvelopeException Damaged(Exception? inner = null) =>
        new("The file is damaged or isn't a signed file.", inner);

    /// <summary>The binary form; null when the bytes are neither that nor base64 of it.</summary>
    private static byte[]? Decode(byte[] bytes)
    {
        const byte sequence = 0x30;
        if (bytes is [sequence, ..])
            return bytes;

        ReadOnlySpan<byte> text = bytes;
        if (text.StartsWith("\uFEFF"u8))
            text = text[3..];
        text = text.Trim(" \t\r\n"u8);
        if (text.StartsWith("-----BEGIN "u8))
        {
            var start = text.IndexOf((byte)'\n');
            var end = text.LastIndexOf("-----END "u8);
            if (start < 0 || end < start)
                return null;
            text = text[start..end].Trim(" \t\r\n"u8);
        }
        // Every CMS object in base64 starts so: a sequence whose length takes more than one byte.
        if (!text.StartsWith("MI"u8))
            return null;

        var binary = new byte[Base64.GetMaxDecodedFromUtf8Length(text.Length)];
        return Base64.DecodeFromUtf8(text, binary, out _, out var written) == OperationStatus.Done ? binary[..written] : null;
    }
}
