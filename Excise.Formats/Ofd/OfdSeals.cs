using System.Formats.Asn1;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// The pictures of electronic seals. A seal is a signed structure (GM/T 0031, GB/T 38540) that holds a
/// picture file or a small OFD document. Only the picture is read: nothing here checks a signature.
/// </summary>
internal sealed class OfdSeals(PdfDocument document, OfdPackage package, DrawingBudget budget, PackageLimits limits, PackagePictureReader readPicture)
{
    private const int MaxDepth = 24;

    private readonly Dictionary<string, Seal?> _seals = [];

    /// <param name="Form">The picture in the PDF.</param>
    /// <param name="Fit">From the picture's space to the unit square, y up.</param>
    /// <param name="IsPicture">It is a picture, whose white square around the seal must not hide the page.</param>
    private sealed record Seal(PdfReference Form, ContentTransform Fit, bool IsPicture);

    /// <summary>Draw a seal over the page.</summary>
    /// <returns>False when its picture cannot be read.</returns>
    public bool Draw(OfdDocument owner, OfdStamp stamp, ContentCanvas canvas, ContentTransform page)
    {
        if (!_seals.TryGetValue(stamp.Signature, out var seal))
            _seals[stamp.Signature] = seal = Read(owner, stamp.Signature);
        if (seal == null)
            return false;
        var box = stamp.Box;
        canvas.Save();
        if (stamp.Visible is { } part)
            canvas.Clip(new PageBounds(box.Left + part.Left, box.Top + part.Top, box.Left + part.Right, box.Top + part.Bottom).Intersect(box).Through(page));
        if (seal.IsPicture)
        {
            var state = new PdfDictionary();
            state.SetName("BM", "Multiply");
            canvas.SetState(state);
        }
        canvas.Concatenate(seal.Fit.Multiply(new ContentTransform(box.Width, 0, 0, -box.Height, box.Left, box.Bottom)).Multiply(page));
        canvas.WriteRaw(canvas.Name("XObject", seal.Form) + " Do");
        canvas.Restore();
        return true;
    }

    private Seal? Read(OfdDocument owner, string signature)
    {
        try
        {
            var root = package.ReadXml(signature);
            // The signature's own value holds the seal too, for a file that leaves the seal out.
            string?[] locations = [root.Child("SignedInfo").Child("Seal").ChildText("BaseLoc"), root.ChildText("SignedValue")];
            foreach (var location in locations)
            {
                if (package.Find(signature, location, owner.Folder) is { } part && FindPicture(package.Read(part), 0) is var (type, data))
                    return type.Trim().Equals("ofd", StringComparison.OrdinalIgnoreCase) ? ReadDocument(data) : ReadPicture(data, type);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // Said in its place on the page.
        }
        return null;
    }

    /// <summary>
    /// The picture in a seal: the first sequence of a type such as "png" or "ofd", the file's bytes, a
    /// width and a height. The standard's versions put it in different places and all write it so.
    /// </summary>
    private static (string Type, byte[] Data)? FindPicture(ReadOnlyMemory<byte> der, int depth)
    {
        if (depth > MaxDepth)
            return null;
        try
        {
            var reader = new AsnReader(der, AsnEncodingRules.BER);
            while (reader.HasData)
            {
                var tag = reader.PeekTag();
                if (!tag.IsConstructed)
                {
                    reader.ReadEncodedValue();
                    continue;
                }
                var content = reader.PeekContentBytes();
                reader.ReadEncodedValue();
                if ((AsPicture(content) ?? FindPicture(content, depth + 1)) is { } found)
                    return found;
            }
        }
        catch (AsnContentException)
        {
            // Not a structure that can be read further.
        }
        return null;
    }

    private static (string, byte[])? AsPicture(ReadOnlyMemory<byte> content)
    {
        try
        {
            var reader = new AsnReader(content, AsnEncodingRules.BER);
            var tag = (UniversalTagNumber)reader.PeekTag().TagValue;
            if (reader.PeekTag().TagClass != TagClass.Universal || tag is not (UniversalTagNumber.IA5String or UniversalTagNumber.UTF8String))
                return null;
            var type = reader.ReadCharacterString(tag);
            var data = reader.ReadOctetString();
            reader.ReadInteger();
            reader.ReadInteger();
            return data.Length > 0 ? (type, data) : null;
        }
        catch (AsnContentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private Seal? ReadPicture(byte[] data, string type)
    {
        return new OfdPictures(document, package, readPicture).Read(data, "seal." + type) is { } image
            ? new Seal(image, ContentTransform.Identity, true)
            : null;
    }

    /// <summary>The first page of a seal that is an OFD document. Seals on it are not followed.</summary>
    private Seal ReadDocument(byte[] data)
    {
        using var inner = new OfdPackage(new MemoryStream(data, writable: false), limits);
        var source = OfdDocument.ReadAll(inner)[0];
        var painter = new OfdPainter(document, inner, budget, readPicture);
        var part = (source.Pages is [var first, ..] ? first.Part : null) ?? throw new InvalidDataException("The seal has no page.");
        var sheet = source.ReadPage(part);
        var area = source.AreaOfPage(sheet.Root);
        var toStream = OfdConverter.ToPage(area);
        var bounds = area.Through(toStream);
        var canvas = new ContentCanvas(document, budget, bounds, ContentTransform.Identity);
        OfdConverter.DrawSheet(source, sheet, painter, canvas, toStream);
        painter.Finish();
        return new Seal(canvas.ToGroup(), new ContentTransform(1 / bounds.Width, 0, 0, 1 / bounds.Height, 0, 0), false);
    }
}
