using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Content.Text.Search;

namespace Excise.Interchange.Invoices;

/// <summary>The values that are looked for on the pages.</summary>
internal enum InvoiceValue { Number, Issued, NetTotal, TaxTotal, GrandTotal, DueTotal, Account }

internal enum InvoiceCheck
{
    /// <summary>The value is in the pages' text. That does not say it stands in the right place.</summary>
    Found,

    /// <summary>It is not, and the page shows another beside a label such as "Total".</summary>
    OtherShown,

    NotFound,
}

/// <param name="InData">The value as the data writes it.</param>
/// <param name="OnPage">What the page shows instead, for <see cref="InvoiceCheck.OtherShown"/>.</param>
internal sealed record InvoiceComparedValue(InvoiceValue Value, string InData, InvoiceCheck Result, string? OnPage = null);

/// <summary>
/// Looks for the main values of the invoice data in the text of the pages (#2762), as values: 1234.56 in the data is
/// 1.234,56 on a German page. The page's text says nothing about pictures, so a page without text can't be compared.
/// </summary>
/// <param name="Values">What was compared. Empty when the pages have no text.</param>
/// <param name="PagesWithoutText">How many pages have none, and may show what was not found.</param>
internal sealed partial record InvoicePageComparison(
    IReadOnlyList<InvoiceComparedValue> Values, int PageCount, int PagesWithoutText)
{
    /// <summary>Below this many letters and digits a page is a picture with a stamp or a page number on it.</summary>
    private const int FewLetters = 20;

    // English, German, French, Italian, Spanish and Dutch. The longer ones first: "total" is in most of them.
    private static readonly (InvoiceValue Value, string[] Labels)[] Labels =
    [
        (InvoiceValue.Issued, ["rechnungsdatum", "belegdatum", "invoice date", "date of invoice", "date de facture", "date de la facture", "data fattura", "fecha de factura", "factuurdatum"]),
        (InvoiceValue.GrandTotal, ["rechnungsbetrag", "rechnungssumme", "gesamtbetrag", "bruttobetrag", "bruttosumme", "gesamtsumme", "endbetrag", "grand total", "total amount", "invoice total", "montant ttc", "total ttc", "totale fattura", "importe total", "totaalbedrag"]),
        (InvoiceValue.DueTotal, ["zahlbetrag", "zu zahlen", "amount due", "balance due", "total due", "due payable", "net à payer", "reste à payer", "te betalen"]),
        (InvoiceValue.NetTotal, ["nettobetrag", "nettosumme", "summe netto", "net total", "subtotal", "total ht", "montant ht"]),
        (InvoiceValue.TaxTotal, ["steuerbetrag", "umsatzsteuer gesamt", "total tax", "total vat", "total tva", "montant tva"]),
    ];

    public bool CanCompare => PagesWithoutText < PageCount;

    public bool HasDifference => Values.Any(v => v.Result != InvoiceCheck.Found);

    /// <summary>
    /// The page shows something else, or not what every invoice shows. Many leave out the net total or the tax,
    /// and an insurer's gives the contract's number instead of its own.
    /// </summary>
    public bool NeedsAttention => Values.Any(v => v.Result == InvoiceCheck.OtherShown
        || (v.Result == InvoiceCheck.NotFound && v.Value is (InvoiceValue.GrandTotal or InvoiceValue.DueTotal or InvoiceValue.Issued or InvoiceValue.Account)));

    /// <param name="pages">The text of each page.</param>
    public static InvoicePageComparison Compare(InvoiceData invoice, IReadOnlyList<string> pages)
    {
        var withText = pages.Where(p => p.Count(char.IsLetterOrDigit) >= FewLetters).ToList();
        var values = new List<InvoiceComparedValue>();
        if (withText.Count == 0)
            return new(values, pages.Count, pages.Count);

        var text = string.Join("\n", withText);
        if (invoice.Number is { } number)
            values.Add(new(InvoiceValue.Number, number, HoldsToken(text, number) ? InvoiceCheck.Found : InvoiceCheck.NotFound));
        if (invoice.Issued is { Value: { } issued } date)
            values.Add(Issued(text, date, issued));
        Sum(InvoiceValue.NetTotal, invoice.NetTotal);
        // A page can list the tax of each rate and leave the adding up to the reader.
        if (invoice.Taxes.Count < 2 || !invoice.Taxes.All(t => t.Amount?.Value is { } tax && (tax == 0 || Shows(text, tax))))
            Sum(InvoiceValue.TaxTotal, invoice.TaxTotal);
        Sum(InvoiceValue.GrandTotal, invoice.GrandTotal);
        Sum(InvoiceValue.DueTotal, invoice.DueTotal);
        foreach (var account in invoice.Accounts)
            values.Add(Account(text, account));
        return new(values, pages.Count, pages.Count - withText.Count);

        void Sum(InvoiceValue kind, InvoiceAmount? amount)
        {
            // Nobody prints "tax 0.00" or "still to pay 0.00", and the same amount is looked for once.
            if (amount?.Value is not { } value || value == 0
                || values.Any(v => v.Value is not (InvoiceValue.Number or InvoiceValue.Issued) && InvoiceAmount.Parse(v.InData) == value))
                return;
            values.Add(Amount(text, kind, amount, value));
        }
    }

    private static bool Shows(string text, decimal value)
    {
        var written = new WrittenValues(value, null);
        return written.Find(text, isMarkup: false).Count > 0 || written.HoldsWholeNumber(text, isMarkup: false);
    }

    private static InvoiceComparedValue Amount(string text, InvoiceValue kind, InvoiceAmount amount, decimal value)
    {
        if (Shows(text, value))
            return new(kind, amount.Written, InvoiceCheck.Found);
        var shown = Beside(text, kind, line => AmountPattern().Matches(line).LastOrDefault()?.Value);
        return new(kind, amount.Written, shown == null ? InvoiceCheck.NotFound : InvoiceCheck.OtherShown, shown);
    }

    private static InvoiceComparedValue Issued(string text, InvoiceDate date, DateOnly value)
    {
        if (new WrittenValues(null, value).Find(text, isMarkup: false).Count > 0)
            return new(InvoiceValue.Issued, date.Written, InvoiceCheck.Found);
        var shown = Beside(text, InvoiceValue.Issued, line =>
            WrittenValues.Dates(line).OrderBy(d => d.Start).Select(d => line[d.Start..d.End]).FirstOrDefault());
        return new(InvoiceValue.Issued, date.Written, shown == null ? InvoiceCheck.NotFound : InvoiceCheck.OtherShown, shown);
    }

    /// <summary>What stands after one of the value's labels, on its line or the next.</summary>
    private static string? Beside(string text, InvoiceValue kind, Func<string, string?> read)
    {
        var lines = text.Split('\n');
        var labels = Labels.First(l => l.Value == kind).Labels;
        string? below = null;
        foreach (var label in labels)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                var at = lines[i].IndexOf(label, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                    continue;
                if (read(lines[i][(at + label.Length)..]) is { } value)
                    return value;
                // The next line may be the first row of a table under this heading, unless it holds nothing else.
                if (i + 1 < lines.Length && read(lines[i + 1]) is { } next && lines[i + 1].Trim().Length <= next.Length + 4)
                    below ??= next;
            }
        }
        return below;
    }

    /// <summary>The page may put spaces into a number, and letters beside it make it another one.</summary>
    private static bool HoldsToken(string text, string token)
    {
        if (token.Length > 200)
            return text.Contains(token, StringComparison.OrdinalIgnoreCase);
        var letters = token.Where(c => !char.IsWhiteSpace(c)).Select(c => Regex.Escape(c.ToString()));
        return Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + string.Join(@"\s?", letters) + @"(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
    }

    // ───────────────────────── bank accounts ─────────────────────────

    private static InvoiceComparedValue Account(string text, InvoiceAccount account)
    {
        if (HoldsToken(text, account.Account))
            return new(InvoiceValue.Account, account.Account, InvoiceCheck.Found);
        var shown = account.IsIban ? string.Join(", ", Ibans(text).Distinct()) : string.Empty;
        return new(InvoiceValue.Account, account.Account,
            shown.Length == 0 ? InvoiceCheck.NotFound : InvoiceCheck.OtherShown, shown.Length == 0 ? null : shown);
    }

    /// <summary>The account numbers on the page whose check digits are right.</summary>
    private static IEnumerable<string> Ibans(string text)
    {
        foreach (Match start in IbanStart().Matches(text))
        {
            var number = new StringBuilder();
            for (var i = start.Index; i < text.Length && number.Length < 34; i++)
            {
                if (char.IsAsciiLetterUpper(text[i]) || char.IsAsciiDigit(text[i]))
                    number.Append(text[i]);
                else if (text[i] is not (' ' or '\u00A0'))
                    break;
                // The shortest there is has 15 (Norway). A country's length is fixed, so the first that fits is it.
                if (number.Length >= 15 && (i + 1 == text.Length || !char.IsAsciiLetterOrDigit(text[i + 1])) && HasRightCheckDigits(number.ToString()))
                {
                    yield return number.ToString();
                    break;
                }
            }
        }
    }

    /// <summary>ISO 13616: the first four characters go last, letters count from 10, and the remainder by 97 is 1.</summary>
    private static bool HasRightCheckDigits(string iban)
    {
        var remainder = 0;
        foreach (var c in iban[4..] + iban[..4])
            remainder = char.IsAsciiDigit(c) ? (remainder * 10 + c - '0') % 97 : (remainder * 100 + c - 'A' + 10) % 97;
        return remainder == 1;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z]{2} ?[0-9]{2}")]
    private static partial Regex IbanStart();

    [GeneratedRegex(@"[0-9]{1,3}(?:[.,'’ \u00A0\u202F]?[0-9]{3})*[.,][0-9]{2}(?![0-9])")]
    private static partial Regex AmountPattern();
}
