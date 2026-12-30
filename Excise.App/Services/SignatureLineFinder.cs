using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.Services;

/// <summary>
/// The lines of a form that a signature or initials go on (#2693): a ruled line, or a row of underscores,
/// with the word for it below, or beside it on the left. It finds the common shapes and misses the others.
/// </summary>
internal static class SignatureLineFinder
{
    private const double ShortestLine = 40;
    private const double ThickestLine = 2;
    private const int FewestUnderscores = 6;

    /// <summary>How far under its line the word may be, in points, and how far to the left of it.</summary>
    private const double LabelBelow = 18;
    private const double LabelBeside = 200;

    private static readonly string[] SignatureWords = ["signature", "signed", "sign"];
    private static readonly string[] InitialsWords = ["initials", "initial"];

    /// <summary>
    /// The lines from the top of the page down, each a rectangle without height, in content points. None on a
    /// page that is shown turned.
    /// </summary>
    internal static IReadOnlyList<PdfRectangle> Find(PdfPage page, bool initials)
    {
        if (page.Rotation != 0)
            return [];
        var wanted = initials ? InitialsWords : SignatureWords;
        var words = page.GetWords();
        var labels = words.Where(w => wanted.Contains(Bare(w.Text), StringComparer.OrdinalIgnoreCase))
            .Select(w => (Box: w.BoundingBox.Normalize(), IsVerb: Bare(w.Text).Equals("sign", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (labels.Count == 0)
            return [];

        // "Signature:______" can be one word, so the letters are looked at and not the words.
        return RuledLines(page).Concat(Underscores(page.Letters))
            .Where(line => labels.Any(label => Belongs(label.Box, label.IsVerb, line)))
            .OrderByDescending(line => line.Bottom).ThenBy(line => line.Left)
            .ToList();
    }

    private static string Bare(string word) => new(word.TakeWhile(c => c != '_').Where(char.IsLetter).ToArray());

    private static bool Belongs(PdfRectangle label, bool isVerb, PdfRectangle line)
    {
        // "Sign" below a line is more often part of a sentence under a heading's rule.
        var below = !isVerb && label.Top <= line.Bottom + 1 && line.Bottom - label.Top <= LabelBelow
            && label.Left >= line.Left - 6 && label.Left <= line.Right;
        var beside = Math.Abs(line.Bottom - label.Bottom) <= label.Height
            && label.Left < line.Left && line.Left - label.Right <= LabelBeside;
        return below || beside;
    }

    private static IEnumerable<PdfRectangle> RuledLines(PdfPage page) =>
        page.GetContentStream().Operators
            .Where(op => op.Name is "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*")
            .Select(op => op.BoundingBox)
            .OfType<PdfRectangle>()
            .Select(box => box.Normalize())
            .Where(box => box.Width >= ShortestLine && box.Height <= ThickestLine)
            .Select(box => box with { Bottom = box.Top });

    private static IEnumerable<PdfRectangle> Underscores(IReadOnlyList<Letter> letters)
    {
        for (var i = 0; i < letters.Count; i++)
        {
            var first = i;
            var row = letters[i].GlyphRectangle.Normalize();
            if (letters[i].Value != "_")
                continue;
            while (i + 1 < letters.Count && letters[i + 1].Value == "_"
                && Math.Abs(letters[i + 1].GlyphRectangle.Normalize().Bottom - row.Bottom) < 1)
                i++;
            var last = letters[i].GlyphRectangle.Normalize();
            if (i - first + 1 >= FewestUnderscores && last.Right - row.Left >= ShortestLine)
                yield return new PdfRectangle(row.Left, row.Bottom, last.Right, row.Bottom);
        }
    }
}
