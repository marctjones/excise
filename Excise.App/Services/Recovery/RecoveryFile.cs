using Excise.Core.Document;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Excise.App.Services.Recovery;

/// <summary>The password given does not open this recovery copy.</summary>
internal sealed class RecoveryPasswordException() : Exception("The password does not open this copy.");

/// <summary>
/// The key for the recovery copies of one open document with a password (#2664). It is made from the
/// document's password the first time it is needed, which takes a moment, so ask for it off the UI
/// thread. Neither the password nor the key is ever written.
/// </summary>
internal sealed class RecoveryKey
{
    private const int Iterations = 600_000;
    private readonly Lazy<byte[]> _key;

    internal RecoveryKey(string password, byte[]? salt = null)
    {
        Salt = salt ?? RandomNumberGenerator.GetBytes(16);
        _key = new Lazy<byte[]>(() =>
            Rfc2898DeriveBytes.Pbkdf2(password, Salt, Iterations, HashAlgorithmName.SHA256, 32));
    }

    internal byte[] Salt { get; }
    internal byte[] Value => _key.Value;
}

/// <summary>
/// The format of a recovery copy (#2664): a header anyone can read, then the unsaved work in chunks,
/// encrypted with AES-256-GCM when the document has a password.
/// </summary>
internal static class RecoveryFile
{
    private static ReadOnlySpan<byte> Signature => "EXCISERC"u8;
    private const int FormatVersion = 1;
    private const int MaxHeaderLength = 1 << 20;

    /// <param name="wholeDocument">The document whose own bytes go into the copy, or null.</param>
    internal static void Write(
        Stream destination, RecoveryHeader header, RecoveryState state, DocumentChanges changes,
        PdfDocument? wholeDocument, RecoveryKey? key, CancellationToken stop)
    {
        header = header with
        {
            IsWholeDocument = wholeDocument != null,
            Salt = key?.Salt ?? [],
            NoncePrefix = key == null ? [] : RandomNumberGenerator.GetBytes(ChunkCipher.NoncePrefixLength),
        };
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, ExciseJsonContext.Default.RecoveryHeader);
        destination.Write(Signature);
        WriteInt(destination, FormatVersion);
        WriteInt(destination, headerBytes.Length);
        destination.Write(headerBytes);

        using var cipher = key == null ? null : new ChunkCipher(key.Value, header.NoncePrefix, headerBytes);
        using var payload = new ChunkWriter(destination, cipher, stop);
        var stateBytes = JsonSerializer.SerializeToUtf8Bytes(state, ExciseJsonContext.Default.RecoveryState);
        WriteInt(payload, stateBytes.Length);
        payload.Write(stateBytes);
        if (wholeDocument != null)
        {
            using var pieces = new PieceWriter(payload);
            if (!wholeDocument.TryCopySourceTo(pieces))
                throw new IOException("The document can no longer be read.");
            pieces.Finish();
        }
        changes.Write(payload);
        payload.Finish();
    }

    /// <exception cref="InvalidDataException">The file is damaged, or another version of Excise wrote it.</exception>
    internal static RecoveryHeader ReadHeader(Stream source) => ReadHeader(source, out _);

    private static RecoveryHeader ReadHeader(Stream source, out byte[] headerBytes)
    {
        try
        {
            Span<byte> signature = stackalloc byte[8];
            source.ReadExactly(signature);
            if (!signature.SequenceEqual(Signature) || ReadInt(source) != FormatVersion)
                throw new InvalidDataException("This is not a copy this version of Excise can read.");
            var length = ReadInt(source);
            if (length is < 0 or > MaxHeaderLength)
                throw new InvalidDataException("The copy is damaged.");
            headerBytes = new byte[length];
            source.ReadExactly(headerBytes);
            return JsonSerializer.Deserialize(headerBytes, ExciseJsonContext.Default.RecoveryHeader)
                ?? throw new InvalidDataException("The copy is damaged.");
        }
        catch (Exception ex) when (ex is EndOfStreamException or JsonException)
        {
            throw new InvalidDataException("The copy is damaged.", ex);
        }
    }

    /// <exception cref="RecoveryPasswordException">The copy is encrypted and this is not its password.</exception>
    /// <exception cref="InvalidDataException">The file is damaged, or another version of Excise wrote it.</exception>
    internal static RecoveredWork Read(Stream source, string? password)
    {
        var header = ReadHeader(source, out var headerBytes);
        if (header.IsEncrypted && password == null)
            throw new RecoveryPasswordException();
        try
        {
            using var cipher = header.IsEncrypted
                ? new ChunkCipher(new RecoveryKey(password!, header.Salt).Value, header.NoncePrefix, headerBytes)
                : null;
            using var payload = new ChunkReader(source, cipher);
            var stateLength = ReadInt(payload);
            if (stateLength < 0)
                throw new InvalidDataException("The copy is damaged.");
            var stateBytes = new byte[stateLength];
            payload.ReadExactly(stateBytes);
            var state = JsonSerializer.Deserialize(stateBytes, ExciseJsonContext.Default.RecoveryState)
                ?? throw new InvalidDataException("The copy is damaged.");
            var document = header.IsWholeDocument ? ExtractDocument(payload, header) : null;
            return new RecoveredWork(header, state, DocumentChanges.Read(payload), document, password);
        }
        catch (Exception ex) when (ex is EndOfStreamException or JsonException or ArgumentException)
        {
            throw new InvalidDataException("The copy is damaged.", ex);
        }
    }

    private static string ExtractDocument(Stream payload, RecoveryHeader header)
    {
        var name = Path.ChangeExtension(Path.GetFileName(header.Path), ".pdf");
        var path = PrivateTempFile.CreateUntilExit("excise-recovered-", string.IsNullOrEmpty(name) ? "Recovered.pdf" : name);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        var buffer = new byte[1 << 16];
        for (var left = ReadInt(payload); left != 0; left = ReadInt(payload))
        {
            if (left < 0)
                throw new InvalidDataException("The copy is damaged.");
            while (left > 0)
            {
                var count = Math.Min(left, buffer.Length);
                payload.ReadExactly(buffer, 0, count);
                file.Write(buffer, 0, count);
                left -= count;
            }
        }
        return path;
    }

    internal static void WriteInt(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    internal static int ReadInt(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[4];
        stream.ReadExactly(bytes);
        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    /// <summary>Bytes of unknown length as pieces, each with its length before it, and a zero after the last.</summary>
    private sealed class PieceWriter(Stream destination) : WriteOnlyStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.IsEmpty)
                return;
            WriteInt(destination, buffer.Length);
            destination.Write(buffer);
        }

        internal void Finish() => WriteInt(destination, 0);
    }
}

/// <summary>
/// Encrypts and opens the chunks of one copy. Each has its own number, so none can be left out, moved or
/// repeated unnoticed, and the last is marked, so the copy cannot be cut short.
/// </summary>
internal sealed class ChunkCipher(byte[] key, byte[] noncePrefix, byte[] header) : IDisposable
{
    internal const int NoncePrefixLength = 8;
    internal const int TagLength = 16;
    private readonly AesGcm _aes = new(key, TagLength);
    private readonly byte[] _headerHash = SHA256.HashData(header);
    private uint _next;

    internal void Encrypt(ReadOnlySpan<byte> plain, Span<byte> encrypted, Span<byte> tag, bool isLast)
    {
        Span<byte> nonce = stackalloc byte[12];
        Span<byte> bound = stackalloc byte[33];
        Prepare(nonce, bound, isLast);
        _aes.Encrypt(nonce, plain, encrypted, tag, bound);
    }

    internal void Decrypt(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> tag, Span<byte> plain, bool isLast)
    {
        var isFirst = _next == 0;
        Span<byte> nonce = stackalloc byte[12];
        Span<byte> bound = stackalloc byte[33];
        Prepare(nonce, bound, isLast);
        try
        {
            _aes.Decrypt(nonce, encrypted, tag, plain, bound);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            // A wrong password fails on the first chunk already.
            throw isFirst ? new RecoveryPasswordException() : new InvalidDataException("The copy is damaged.", ex);
        }
    }

    private void Prepare(Span<byte> nonce, Span<byte> bound, bool isLast)
    {
        if (noncePrefix.Length != NoncePrefixLength)
            throw new InvalidDataException("The copy is damaged.");
        noncePrefix.CopyTo(nonce);
        BinaryPrimitives.WriteUInt32LittleEndian(nonce[NoncePrefixLength..], checked(_next++));
        _headerHash.CopyTo(bound);
        bound[^1] = isLast ? (byte)1 : (byte)0;
    }

    public void Dispose() => _aes.Dispose();
}

/// <summary>
/// The unsaved work in chunks of about 1 MB: a length, negative for the last chunk, then the bytes and,
/// when encrypted, their tag.
/// </summary>
internal sealed class ChunkWriter(Stream destination, ChunkCipher? cipher, CancellationToken stop) : WriteOnlyStream
{
    internal const int ChunkLength = 1 << 20;
    private readonly byte[] _chunk = new byte[ChunkLength];
    private readonly byte[] _encrypted = cipher == null ? [] : new byte[ChunkLength];
    private int _count;

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            if (_count == ChunkLength)
                WriteChunk(isLast: false);
            var take = Math.Min(buffer.Length, ChunkLength - _count);
            buffer[..take].CopyTo(_chunk.AsSpan(_count));
            _count += take;
            buffer = buffer[take..];
        }
    }

    internal void Finish() => WriteChunk(isLast: true);

    private void WriteChunk(bool isLast)
    {
        // An IOException, so that the half-written file is removed as after any failed write.
        if (stop.IsCancellationRequested)
            throw new IOException("The copy is no longer needed.");
        RecoveryFile.WriteInt(destination, isLast ? ~_count : _count);
        var plain = _chunk.AsSpan(0, _count);
        if (cipher == null)
        {
            destination.Write(plain);
        }
        else
        {
            Span<byte> tag = stackalloc byte[ChunkCipher.TagLength];
            cipher.Encrypt(plain, _encrypted.AsSpan(0, _count), tag, isLast);
            destination.Write(_encrypted.AsSpan(0, _count));
            destination.Write(tag);
        }
        _count = 0;
    }
}

/// <summary>Reads what <see cref="ChunkWriter"/> wrote.</summary>
internal sealed class ChunkReader(Stream source, ChunkCipher? cipher) : Stream
{
    private byte[] _chunk = [];
    private int _position;
    private bool _wasLast;

    public override int Read(Span<byte> buffer)
    {
        while (_position == _chunk.Length)
        {
            if (_wasLast || buffer.IsEmpty)
                return 0;
            ReadChunk();
        }
        var take = Math.Min(buffer.Length, _chunk.Length - _position);
        _chunk.AsSpan(_position, take).CopyTo(buffer);
        _position += take;
        return take;
    }

    private void ReadChunk()
    {
        var length = RecoveryFile.ReadInt(source);
        _wasLast = length < 0;
        if (_wasLast)
            length = ~length;
        if (length > ChunkWriter.ChunkLength)
            throw new InvalidDataException("The copy is damaged.");
        var bytes = new byte[length];
        source.ReadExactly(bytes);
        if (cipher != null)
        {
            Span<byte> tag = stackalloc byte[ChunkCipher.TagLength];
            source.ReadExactly(tag);
            var plain = new byte[length];
            cipher.Decrypt(bytes, tag, plain, _wasLast);
            bytes = plain;
        }
        (_chunk, _position) = (bytes, 0);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>What a stream that is only written to has to say about the rest.</summary>
internal abstract class WriteOnlyStream : Stream
{
    public abstract override void Write(ReadOnlySpan<byte> buffer);
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
