using System.Text;
using Excise.Core.Localization;
using Excise.Objects.Localization;

namespace Excise.Forms.Calculation;

/// <summary>What a formatted field shows: its text, and whether the format draws it red.</summary>
internal readonly record struct FormattedValue(string Text, bool IsRed = false);

/// <summary>
/// One of Acrobat's standard field formats (#2369): how a value is shown, how it is edited, and what a
/// typed text stores. The stored value stays plain, so a calculation reads the same number in any reader.
/// </summary>
internal abstract class FormFieldFormat
{
    /// <summary>What the page shows for <paramref name="stored"/>; null when the value does not fit the format.</summary>
    internal abstract FormattedValue? Display(string stored);

    /// <summary>What an input shows while <paramref name="stored"/> is edited.</summary>
    internal virtual string Edit(string stored) => stored;

    /// <summary>
    /// The value to store for a typed text, or null when the text does not fit, and then
    /// <see cref="Expected"/> completes the sentence "Enter ...".
    /// </summary>
    internal abstract string? Accept(string typed);

    internal abstract string Expected { get; }

    /// <summary>
    /// The format a field's <c>/F</c> or <c>/K</c> call names; null for a function that is not a standard
    /// format, or one called with arguments it does not take.
    /// </summary>
    internal static FormFieldFormat? Create(FormScriptCall call)
    {
        var a = call.Arguments;
        switch (call.Function)
        {
            case "AFNumber_Format" or "AFNumber_Keystroke"
                when a.Count == 6 && Int(a, 0) is >= 0 and <= NumberFormat.MaxDecimals and var decimals
                    && Int(a, 1) is { } separators && Int(a, 2) is { } negative && a[4] is string currency:
                return new NumberFormat(decimals, Math.Clamp(separators, 0, 4), negative, currency, IsTrue(a[5]));
            case "AFPercent_Format" or "AFPercent_Keystroke"
                when a.Count is 2 or 3 && Int(a, 0) is >= 0 and <= NumberFormat.MaxDecimals and var decimals && Int(a, 1) is { } separators:
                return new PercentFormat(decimals, Math.Clamp(separators, 0, 4), a.Count == 3 && IsTrue(a[2]));
            case "AFDate_FormatEx" or "AFDate_KeystrokeEx" or "AFTime_FormatEx" or "AFTime_KeystrokeEx"
                when a.Count == 1 && a[0] is string { Length: > 0 } mask:
                return new DateFormat(mask);
            case "AFDate_Format" or "AFDate_Keystroke"
                when a.Count == 1 && Int(a, 0) is { } n && n >= 0 && n < FormDates.DateMasks.Length:
                return new DateFormat(FormDates.DateMasks[n]);
            case "AFTime_Format" or "AFTime_Keystroke"
                when a.Count == 1 && Int(a, 0) is { } n && n >= 0 && n < FormDates.TimeMasks.Length:
                return new DateFormat(FormDates.TimeMasks[n]);
            case "AFSpecial_Format" or "AFSpecial_Keystroke" when a.Count == 1 && Int(a, 0) is >= 0 and <= 3 and var kind:
                return new SpecialFormat(kind);
            case "AFSpecial_KeystrokeEx" when a.Count == 1 && a[0] is string mask:
                return new MaskFormat(mask);
            default:
                return null;
        }
    }

    internal static int? Int(IReadOnlyList<object> arguments, int index) =>
        Number(arguments[index]) is { } n && Math.Abs(n) < 1e6 ? (int)Math.Floor(n) : null;

    /// <summary>A number argument, also when the script quotes it.</summary>
    internal static double? Number(object argument) => argument switch
    {
        double n => n,
        string s => FormNumbers.Read(s),
        _ => null,
    };

    internal static bool IsTrue(object argument) => argument switch
    {
        bool b => b,
        double n => n != 0,
        string s => s.Length > 0,
        _ => false,
    };
}

/// <summary><c>AFNumber_Format(nDec, sepStyle, negStyle, currStyle, strCurrency, bCurrencyPrepend)</c>.</summary>
internal sealed class NumberFormat(int decimals, int separators, int negative, string currency, bool currencyFirst) : FormFieldFormat
{
    internal const int MaxDecimals = 30;

    private bool CommaDecimal => separators is 2 or 3;

    internal override FormattedValue? Display(string stored)
    {
        if (FormNumbers.Read(stored) is not { } value)
            return null;
        // negStyle: 0 is a minus sign, 1 red instead of a sign, 2 parentheses, 3 red parentheses.
        var isNegative = value < 0;
        var number = FormNumbers.ToDisplay(Math.Abs(value), decimals, separators);
        var text = currencyFirst ? currency + number : number + currency;
        if (isNegative)
            text = negative switch { 0 => "-" + text, 2 or 3 => "(" + text + ")", _ => text };
        return new FormattedValue(text, isNegative && negative is 1 or 3);
    }

    internal override string Edit(string stored) =>
        CommaDecimal && FormNumbers.Normalize(stored, commaDecimal: false) == stored ? stored.Replace('.', ',') : stored;

    internal override string? Accept(string typed)
    {
        var symbol = currency.Trim();
        return FormNumbers.Normalize(symbol.Length > 0 ? typed.Replace(symbol, "", StringComparison.Ordinal) : typed, CommaDecimal);
    }

    internal override string Expected => MessageText.Format(Messages.ANumberSuchAs, FormNumbers.ToDisplay(1234.5, decimals == 0 ? 0 : 2, separators));
}

/// <summary><c>AFPercent_Format(nDec, sepStyle, bPercentPrepend)</c>: 0.05 is shown as 5%.</summary>
internal sealed class PercentFormat(int decimals, int separators, bool percentFirst) : FormFieldFormat
{
    private bool CommaDecimal => separators is 2 or 3;

    internal override FormattedValue? Display(string stored)
    {
        if (FormNumbers.Read(stored) is not { } value)
            return null;
        var number = FormNumbers.ToDisplay(value * 100, decimals, separators);
        return new FormattedValue(percentFirst ? "%" + number : number + "%");
    }

    internal override string Edit(string stored) =>
        CommaDecimal && FormNumbers.Normalize(stored, commaDecimal: false) == stored ? stored.Replace('.', ',') : stored;

    /// <summary>The field stores a fraction, so "5%" stores 0.05. A bare "5" stores 5, as in every reader.</summary>
    internal override string? Accept(string typed)
    {
        var text = typed.Trim();
        if (!text.Contains('%'))
            return FormNumbers.Normalize(text, CommaDecimal);
        return FormNumbers.Normalize(text.Trim('%', ' ', '\u00A0'), CommaDecimal) is { } percent ? Hundredth(percent) : null;
    }

    /// <summary>A plain decimal divided by 100 by moving its point, so 7.25% is 0.0725 exactly.</summary>
    private static string Hundredth(string number)
    {
        var sign = number[0] == '-' ? "-" : "";
        var digits = number[sign.Length..];
        var point = digits.IndexOf('.');
        var fraction = point < 0 ? "" : digits[(point + 1)..];
        var whole = (point < 0 ? digits : digits[..point]).PadLeft(3, '0');
        return sign + whole[..^2] + ("." + whole[^2..] + fraction).TrimEnd('0').TrimEnd('.');
    }

    internal override string Expected => Messages.APercentageSuchAs5;
}

/// <summary>Dates and times by mask.</summary>
internal sealed class DateFormat(string mask) : FormFieldFormat
{
    internal override FormattedValue? Display(string stored) =>
        FormDates.Parse(stored, mask, DateTime.Today) is { } date ? new FormattedValue(FormDates.Format(date, mask)) : null;

    /// <summary>
    /// Stores the date as the field shows it: the one text every reader reads back as the same date. A full date
    /// typed into a "mmm-yy" field stores its month and year.
    /// </summary>
    internal override string? Accept(string typed)
    {
        if (FormDates.Parse(typed, mask, DateTime.Today) is not { } date)
            return null;
        var formatted = FormDates.Format(date, mask);
        return Display(formatted)?.Text == formatted ? formatted : typed.Trim();
    }

    internal override string Expected => MessageText.Format(Messages.ADateOrTimeAsSuch, mask, FormDates.Format(DateTime.Today.AddHours(14).AddMinutes(30), mask));
}

/// <summary><c>AFSpecial_Format(n)</c>: 0 is a ZIP code, 1 ZIP+4, 2 a phone number, 3 a Social Security number.</summary>
internal sealed class SpecialFormat(int kind) : FormFieldFormat
{
    internal override FormattedValue? Display(string stored)
    {
        var digits = Digits(stored);
        return Mask(digits.Length) is { } mask ? new FormattedValue(MaskFormat.Fill(mask, digits)) : null;
    }

    internal override string? Accept(string typed)
    {
        var text = typed.Trim();
        return text.All(c => char.IsAsciiDigit(c) || c is '-' or '(' or ')' or '.' || char.IsWhiteSpace(c)) && Mask(Digits(text).Length) != null
            ? text
            : null;
    }

    private string? Mask(int digits) => (kind, digits) switch
    {
        (0, 5) => "99999",
        (1, 9) => "99999-9999",
        (2, 7) => "999-9999",
        (2, 10) => "(999) 999-9999",
        (3, 9) => "999-99-9999",
        _ => null,
    };

    private static string Digits(string text) => string.Concat(text.Where(char.IsAsciiDigit));

    internal override string Expected => kind switch
    {
        0 => Messages.A5DigitZIPCode,
        1 => Messages.A9DigitZIPCodeSuch,
        2 => Messages.APhoneNumberOf7Or,
        _ => Messages.A9DigitSocialSecurityNumber,
    };
}

/// <summary>
/// <c>AFSpecial_KeystrokeEx(mask)</c>: 9 is a digit, A a letter, O a letter or digit, X anything, and any other
/// character is itself. It limits what can be typed; what is stored is what is shown.
/// </summary>
internal sealed class MaskFormat(string mask) : FormFieldFormat
{
    internal override FormattedValue? Display(string stored) => new FormattedValue(stored);

    internal override string? Accept(string typed)
    {
        if (mask.Length == 0 || Matches(typed, mask))
            return typed;
        // The separators may be left out: "1234567" for 999-9999.
        var places = string.Concat(mask.Where(IsPlace));
        return Matches(typed, places) ? Fill(mask, typed) : null;
    }

    private static bool Matches(string text, string mask) => text.Length == mask.Length
        && text.Zip(mask).All(p => p.Second switch
        {
            '9' => char.IsAsciiDigit(p.First),
            'A' => char.IsAsciiLetter(p.First),
            'O' => char.IsAsciiLetterOrDigit(p.First),
            'X' => true,
            _ => p.First == p.Second,
        });

    private static bool IsPlace(char c) => c is '9' or 'A' or 'O' or 'X';

    /// <summary>The mask with its places taken, in order, from <paramref name="characters"/>.</summary>
    internal static string Fill(string mask, string characters)
    {
        var text = new StringBuilder();
        var next = 0;
        foreach (var c in mask)
            text.Append(IsPlace(c) ? characters[next++] : c);
        return text.ToString();
    }

    internal override string Expected => MessageText.Format(Messages.TextThatFits, mask);
}
