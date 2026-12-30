namespace Excise.Content.Text;

/// <summary>
/// Folds Arabic presentation forms — the shaped positional glyphs of
/// U+FB50–U+FDFF (Arabic Presentation Forms-A, incl. lam-alef ligatures) and
/// U+FE70–U+FEFF (Forms-B) — to their base-letter compatibility
/// decompositions, so a search needle typed in base letters (U+0621–U+064A…)
/// can match text a PDF stores in shaped form. See issue #632.
/// </summary>
/// <remarks>
/// <para>
/// Folding is for MATCHING only. Extraction (<c>page.Text</c>, letters,
/// operator text) keeps the raw presentation-form code points: glyph-level
/// removal pairs operator characters with letters one-to-one on the raw
/// values, and extraction parity is measured against independent extractors
/// that also report the raw <c>/ToUnicode</c> mapping. Callers fold both the
/// needle and the haystack view they search — never the stored text.
/// </para>
/// <para>
/// The fold is the Unicode compatibility decomposition (NFKC) of each
/// character in the two Arabic presentation blocks, and nothing else. It is
/// deliberately NOT a whole-string NFKC: that would also rewrite unrelated
/// compatibility characters (fi/fl ligatures, fullwidth forms, superscripts)
/// and change matching behavior for non-Arabic text. Characters outside the
/// two blocks — including the Hebrew presentation block U+FB1D–U+FB4F —
/// pass through untouched.
/// </para>
/// <para>
/// Note the fold can change length: lam-alef ligatures expand to two base
/// letters (U+FEFC → U+0644 U+0627), so callers doing index arithmetic must
/// do it consistently in either raw or folded space, not across the two.
/// </para>
/// </remarks>
internal static class ArabicPresentationForms
{
    /// <summary>
    /// True when <paramref name="c"/> is in an Arabic presentation-form block
    /// (U+FB50–U+FDFF or U+FE70–U+FEFF).
    /// </summary>
    public static bool IsPresentationForm(char c) =>
        (c >= (char)0xFB50 && c <= (char)0xFDFF) ||
        (c >= (char)0xFE70 && c <= (char)0xFEFF);

    /// <summary>
    /// True when any character of <paramref name="text"/> is an Arabic
    /// presentation form.
    /// </summary>
    public static bool ContainsPresentationForms(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text)
            if (IsPresentationForm(c)) return true;
        return false;
    }

    /// <summary>
    /// Replace every Arabic presentation-form character with its base-letter
    /// compatibility decomposition (e.g. U+FEB3 → U+0633; lam-alef U+FEFC →
    /// U+0644 U+0627). All other characters are returned unchanged; when the
    /// input contains no presentation forms the original string instance is
    /// returned.
    /// </summary>
    public static string Fold(string text) => string.IsNullOrEmpty(text) ? text : LetterFold.Apply<Forms>(text);

    private readonly struct Forms : ILetterFold
    {
        public static bool Folds(char c) => IsPresentationForm(c);
        public static string Of(char c) => LetterFold.CompatibilityForm(c);
    }
}
