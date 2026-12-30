using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// What the glyph scrub knows about one font: its program, maps, codes
/// drawn before and after, and why it cannot be edited.
/// </summary>
internal sealed class FontGlyphInfo
{
    public required object Key;
    public required PdfDictionary Font;
    public required string Label;
    public PdfDictionary? CidFont;
    public PdfStream? Program;
    public bool ProgramIsBareCff;
    public PdfStream? CidToGidMap;
    public PdfDictionary? CharProcs;                  // a Type3 font's glyph procedures by name
    public Func<int, string?>? ProcName;              // code → its /CharProcs name
    public Type1GlyphEditor.Glyphs? Type1;            // a Type1 font's /FontFile or /Type1C program: glyphs by /CharStrings index
    public int? Length1, Length2;
    public PdfStream? ToUnicode;
    public bool IsCid;
    public string? Refusal;
    public Func<int, int, IEnumerable<int>>? GidsOf;   // (code, cid) → candidate gids

    public HashSet<int> CodesBefore = new(), CidsBefore = new(), CodesKept = new(), CidsKept = new();
    public HashSet<int> RemovedCodes = new(), RemovedCids = new();
    public Dictionary<int, string> Unicode = new();
    public bool Uncertain;

    /// <summary>A form field names the font, so a viewer may draw the field's next value with it.</summary>
    public bool InField;
}
