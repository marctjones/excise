using System;
using System.IO;
using System.Threading;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Cms;

namespace Excise.Core.Signatures;

/// <summary>
/// The parts of a file a signature covers, read from the file each time they are hashed, so a large
/// file is never held in memory (#2592). The stream stays the caller's.
/// </summary>
internal sealed class SignedByteRanges(
    Stream file, CancellationToken cancellationToken, params (long Start, long Length)[] ranges) : CmsTypedData
{
    public DerObjectIdentifier ContentType => CmsObjectIdentifiers.Data;

    public void Write(Stream outStream)
    {
        var buffer = new byte[1 << 16];
        foreach (var (start, length) in ranges)
        {
            file.Position = start;
            for (var left = length; left > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = file.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                if (read == 0)
                    throw new EndOfStreamException("The file is shorter than the range its signature covers.");
                outStream.Write(buffer, 0, read);
                left -= read;
            }
        }
    }
}
