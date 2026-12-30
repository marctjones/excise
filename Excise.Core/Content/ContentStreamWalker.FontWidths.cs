using System.Collections.Generic;
using Excise.Core.Content;
using Excise.Core.Primitives;

namespace Excise.Core.Content;

partial class ContentStreamWalker
{
    /// <summary>One code of a font: the text it stands for and its advance in thousandths of an em.</summary>
    internal readonly record struct FontCode(int Code, string Text, double Width);

    /// <summary>
    /// Every code of <paramref name="font"/> that the font names and gives a width, read and priced as the walk
    /// reads and prices them. For measuring text that is not on the page. A letter that is missing here has no
    /// width in the file: a subset font leaves out what the document doesn't use.
    /// </summary>
    internal static IReadOnlyList<FontCode> CodesOf(IPdfPageContent page, PdfDictionary font)
    {
        var walker = new ContentStreamWalker([], page);
        walker.SelectFont(font);
        if (walker._isVerticalWriting) return [];

        var codes = new List<FontCode>();
        if (!walker._is2ByteFont)
        {
            for (var code = 0; code < 256; code++)
            {
                // A width of zero is how a subset font marks a code it has no letter for.
                var width = walker.GetCharWidth(code);
                if (width > 0) codes.Add(new FontCode(code, walker._decoder.Decode(code, code, null), width));
            }
            return codes;
        }

        var cmap = walker._registeredEncodingCMap;
        var bytes = new byte[2];
        for (var code = 0; code <= 0xFFFF; code++)
        {
            var cid = code;
            if (cmap != null)
            {
                bytes[0] = (byte)(code >> 8);
                bytes[1] = (byte)code;
                using var decoded = cmap.DecodeDetailed(bytes).GetEnumerator();
                if (!decoded.MoveNext() || decoded.Current.ByteLength != 2) continue;
                cid = decoded.Current.Cid;
            }
            Add(code, cid);
        }
        if (cmap != null)
        {
            for (var code = 0; code <= 0xFF; code++)
            {
                using var decoded = cmap.DecodeDetailed([(byte)code]).GetEnumerator();
                if (decoded.MoveNext() && decoded.Current.ByteLength == 1) Add(code, decoded.Current.Cid);
            }
        }
        return codes;

        void Add(int code, int cid)
        {
            if (walker._decoder.DecodeNamed(code, cid, walker._registeredCidToUnicode) is not { Length: > 0 } text) return;
            var width = walker.GetCharWidth(cid);
            if (width > 0) codes.Add(new FontCode(code, text, width));
        }
    }
}
