using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// Signature blocks that stand next to each other (#2926), as at the end of EU acts and contracts. The selected text
/// reads them row by row, which mixes the names and titles; the copy has one block after the other.
/// </summary>
internal static partial class CopiedFormatting
{
    /// <summary>A stretch of a line without a wide space in it.</summary>
    private readonly record struct Piece(int Start, int End, double Left, double Right);

    /// <summary>
    /// Two columns of words can as well be labels with their values, which have to stay rows. In signature blocks some
    /// row starts the same way in each column: "For the European Parliament" and "For the Council", or "Name:" twice.
    /// </summary>
    private static void SeparateSignatureBlocks(List<object> content, string text, Letter?[] owners)
    {
        for (var i = 0; i < content.Count; i++)
        {
            if (SignatureRows(content, i, text, owners) is not { } rows) continue;
            var columns = rows.Max(row => row.Count);
            var separated = new List<object>();
            for (var column = 0; column < columns; column++)
            {
                var isFirst = true;
                for (var r = 0; r < rows.Count; r++)
                {
                    if (rows[r].Find(piece => piece.Column == column).Piece is not { End: > 0 } piece) continue;
                    var line = (Line)content[i + r];
                    separated.Add(Measure(text, owners, piece.Start, piece.End) with
                    {
                        AfterGap = isFirst && column > 0 || line.AfterGap, AfterTable = line.AfterTable && separated.Count == 0,
                    });
                    isFirst = false;
                }
            }
            content.RemoveRange(i, rows.Count);
            content.InsertRange(i, separated);
            i += separated.Count - 1;
            if (i + 1 < content.Count && content[i + 1] is Line next) content[i + 1] = next with { AfterGap = true };
        }
    }

    /// <returns>The pieces of each row from <paramref name="first"/> on, with their columns; null when no signature blocks start there.</returns>
    private static List<List<(int Column, Piece Piece)>>? SignatureRows(List<object> content, int first, string text, Letter?[] owners)
    {
        const int mostRows = 15;
        if (PiecesOf(content[first]) is not { Count: > 1 } top) return null;
        var columns = top.ConvertAll(piece => (piece.Left, piece.Right));
        var rows = new List<List<(int Column, Piece Piece)>>();
        var last = 0; // up to the last row with something beside the first column
        for (var i = first; i < content.Count && rows.Count <= mostRows; i++)
        {
            if (i > first && IsFarBelow((Line)content[i - 1], content[i])) break;
            if (PiecesOf(content[i]) is not { } pieces || Place(pieces) is not { } row) break;
            rows.Add(row);
            if (row[^1].Column > 0) last = rows.Count;
        }
        rows.RemoveRange(last, rows.Count - last);
        var whole = rows.Where(row => row.Count == columns.Count).ToList();
        return rows.Count <= mostRows && whole.Count > 1 && whole.Exists(row => StartAlike(row.ConvertAll(cell => text[cell.Piece.Start..cell.Piece.End]))) ? rows : null;

        List<Piece>? PiecesOf(object item) =>
            item is Line { Upright: true, InTable: false, IsRunning: false } line ? PiecesOfLine(line, text, owners) : null;

        // Room for a signature is allowed.
        static bool IsFarBelow(Line above, object item) =>
            item is not Line line || IsTopOfColumn(above, line) || above.Baseline - line.Baseline > 6 * above.Size;

        // The columns must stay apart, with all rows in them.
        List<(int Column, Piece Piece)>? Place(List<Piece> pieces)
        {
            var row = new List<(int Column, Piece Piece)>();
            foreach (var piece in pieces)
            {
                var column = pieces.Count == columns.Count ? row.Count : columns.FindIndex(c => c.Left < piece.Right && piece.Left < c.Right);
                if (column < 0 || (row.Count > 0 && column <= row[^1].Column)) return null;
                var wider = (Left: Math.Min(columns[column].Left, piece.Left), Right: Math.Max(columns[column].Right, piece.Right));
                if ((column > 0 && columns[column - 1].Right >= wider.Left) || (column + 1 < columns.Count && columns[column + 1].Left <= wider.Right)) return null;
                columns[column] = wider;
                row.Add((column, piece));
            }
            return row;
        }
    }

    private static List<Piece>? PiecesOfLine(Line line, string text, Letter?[] owners)
    {
        var pieces = new List<Piece>();
        for (var i = line.Start; i < line.End; i++)
        {
            if (char.IsWhiteSpace(text[i]) || owners[i] is not { } letter) continue;
            var box = letter.GlyphRectangle.Normalize();
            if (pieces.Count > 0 && box.Left < pieces[^1].Left) return null; // not in the order of the page
            if (pieces.Count == 0 || box.Left - pieces[^1].Right > 2.5 * line.Size) pieces.Add(new Piece(i, i + 1, box.Left, box.Right));
            else pieces[^1] = pieces[^1] with { End = i + 1, Right = Math.Max(pieces[^1].Right, box.Right) };
        }
        return pieces;
    }

    /// <summary>"Yes" or an amount in each column is a row of a table.</summary>
    private static bool StartAlike(List<string> cells)
    {
        var words = cells.ConvertAll(cell => cell.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return char.IsLetter(words[0][0][0]) && words.TrueForAll(own => string.Equals(own[0], words[0][0], StringComparison.OrdinalIgnoreCase)
            && (own.Length > 1 || own[0].EndsWith(':')));
    }
}
