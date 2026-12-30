namespace Excise.TestSupport.Content;

/// <summary>
/// One-page PDFs for the #2242 word-break shapes found on real producers: each
/// fixture is a content stream plus the words MuPDF and poppler read from it.
/// Shared so the always-run unit test (<c>WordGapEmTests</c>) and the oracle
/// test (<c>WordGapOracleTests</c>) exercise the same bytes.
/// </summary>
internal static class WordGapFixtures
{
    internal sealed record Fixture(string Name, string Content, string[] Words, string FontObject)
    {
        public byte[] Build() => ContentStreamFixture.Build(Content, fontObject: FontObject);
        public override string ToString() => Name;
    }

    private const string Helvetica =
        "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n";

    /// <summary>Helvetica with code 2 named <c>/fi</c>, so the glyph decodes to U+FB01.</summary>
    private const string HelveticaWithFi =
        "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica "
      + "/Encoding << /Type /Encoding /BaseEncoding /WinAnsiEncoding /Differences [ 2 /fi ] >> >>\nendobj\n";

    public static readonly Fixture[] All =
    [
        // PageMaker / InDesign / Acrobat OCR idiom: 1 Tf, size in Tm, letters
        // tracked by Tc = 0.05 em (0.55 pt). Split before #2242
        // because the bar was 0.25 x Tfs = 0.25 pt.
        new("unit-font-size-tracking",
            "BT /F1 1 Tf 0.05 Tc 11 0 0 11 72 700 Tm (From the Administrator) Tj ET",
            ["From", "the", "Administrator"], Helvetica),

        // pdfTeX word glue as TJ kerning, 0.235 em at a real 8.966 Tf
        // (govdocs1/500018.pdf p6). Fused before #2242 under a 0.25 em bar.
        new("pdftex-kerned-word-gaps",
            "BT /F1 8.966 Tf 72 650 Td [(and)-235(DEX)-234(are)-235(doing)] TJ ET",
            ["and", "DEX", "are", "doing"], Helvetica),

        // A negative Tf under a negative-scale Tm writes upright, left to right
        // (safedocs/0086649.pdf). The walker took the advance as turned by pi.
        new("negative-font-size",
            "BT /F1 -9 Tf -1 0 0 -1 72 600 Tm (Simultaneously only exercises) Tj ET",
            ["Simultaneously", "only", "exercises"], Helvetica),

        // A large initial on the line must not set the line's em: a 27 pt "B"
        // made 9 pt body text read as degenerate-width (safedocs/0082167.pdf p3).
        new("drop-cap-line",
            "BT /F1 27 Tf 72 550 Td (B) Tj ET BT /F1 9 Tf 110 555 Td (name amount kWh payment) Tj ET",
            ["B", "name", "amount", "kWh", "payment"], Helvetica),

        // Small per-glyph Tc (0.025 em) plus a TJ word gap: 0.17 em in all, as
        // PageMaker sets them (safedocs/0126272.pdf). Tracking under the bar is
        // not taken out of the gap, so the words stay apart.
        new("small-tracking-word-gap",
            "BT /F1 10 Tf 0.25 Tc 72 450 Td [(Albuquerque)-145(March)] TJ ET",
            ["Albuquerque", "March"], Helvetica),

        // The fi ligature glyph is spelled out in joined text, as the references do.
        new("fi-ligature",
            "BT /F1 12 Tf 72 500 Td (\u0002nd the \u0002rst \u0002eld) Tj ET",
            ["find", "the", "first", "field"], HelveticaWithFi),

        // Letters at size 220 on a page scaled by 0.05 are 11 pt tall. Measured against 220 the widths
        // looked like none at all, and every wide letter was followed by a space (pdf.js issue14117).
        new("large-font-size-scaled-down",
            "q 0.05 0 0 0.05 0 0 cm BT /F1 220 Tf 1440 9000 Td (hypotensive with levophed requirements) Tj ET Q",
            ["hypotensive", "with", "levophed", "requirements"], Helvetica),

        // The same, with a gap between the words and no space (pdf.js issue17808).
        new("scaled-down-word-gap",
            "q 0.24 0 0 0.24 0 0 cm BT /F1 50 Tf 300 1600 Td [(EZPay)-250(Form)] TJ ET Q",
            ["EZPay", "Form"], Helvetica),
    ];
}
