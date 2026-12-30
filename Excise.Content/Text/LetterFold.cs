using System;
using System.Text;

namespace Excise.Content.Text;

/// <summary>Which characters a fold replaces, and with what.</summary>
internal interface ILetterFold
{
    static abstract bool Folds(char c);

    /// <summary>What <paramref name="c"/>, one of those characters, becomes; empty when it goes.</summary>
    static abstract string Of(char c);
}

/// <summary>The one loop that replaces special letters for matching (#2916).</summary>
internal static class LetterFold
{
    private const char FormsStart = '\uFB00';
    private static readonly string?[] CompatibilityForms = new string?[char.MaxValue - FormsStart + 1];

    /// <summary><paramref name="text"/> with its letters folded; the same instance when it has none to fold.</summary>
    /// <remarks>The fold is a type and not a delegate, so each is compiled into a loop of its own: search runs all text through this.</remarks>
    public static string Apply<TFold>(string text) where TFold : struct, ILetterFold
    {
        for (var first = 0; first < text.Length; first++)
        {
            if (TFold.Folds(text[first]))
                return ApplyFrom<TFold>(text, first);
        }
        return text;
    }

    private static string ApplyFrom<TFold>(string text, int first) where TFold : struct, ILetterFold
    {
        var folded = new StringBuilder(text.Length + 8);
        folded.Append(text, 0, first);
        for (var i = first; i < text.Length; i++)
        {
            var c = text[i];
            if (TFold.Folds(c))
                folded.Append(TFold.Of(c));
            else
                folded.Append(c);
        }
        return folded.ToString();
    }

    /// <summary>
    /// The compatibility decomposition (NFKC) of one character from U+FB00 on. One that has none, or is not
    /// assigned, stays itself. NFKC and not NFKD, so that alef with madda becomes U+0622, which a user types.
    /// </summary>
    public static string CompatibilityForm(char c) => CompatibilityForms[c - FormsStart] ??= Decompose(c);

    private static string Decompose(char c)
    {
        try
        {
            return c.ToString().Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return c.ToString();
        }
    }
}
