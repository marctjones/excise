using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Core.Invoices;
using Excise.Core.Primitives;

namespace Excise.App.Services;

/// <summary>Invoice data in words and in the reader's own way of writing amounts and dates (#2762).</summary>
internal static class InvoiceText
{
    /// <summary>The kind of document, from its UNTDID 1001 code.</summary>
    public static string Kind(string? typeCode) => typeCode switch
    {
        "381" => "Credit note",
        "384" => "Corrected invoice",
        "389" => "Self-billed invoice",
        "261" => "Self-billed credit note",
        "326" or "875" => "Partial invoice",
        "876" => "Partial final invoice",
        "877" => "Final invoice",
        "386" => "Prepayment invoice",
        null or "380" => "Invoice",
        _ => $"Invoice (type {Shown(typeCode)})",
    };

    /// <summary>The units invoices use most, from UN/ECE Recommendation 20; any other is shown as its code.</summary>
    private static string Unit(string code) => code switch
    {
        "C62" or "H87" or "EA" or "NAR" or "PCE" or "XPP" => "pcs",
        "HUR" => "h",
        "MIN" => "min",
        "DAY" => "days",
        "WEE" => "weeks",
        "MON" => "months",
        "ANN" => "years",
        "KGM" => "kg",
        "GRM" => "g",
        "TNE" => "t",
        "LTR" => "l",
        "MTR" => "m",
        "KMT" or "KTM" => "km",
        "MTK" => "m²",
        "MTQ" => "m³",
        "KWH" => "kWh",
        "LS" => "lump sum",
        "SET" => "sets",
        "P1" => "%",
        _ => Shown(code),
    };

    /// <summary>The kind of tax (UNTDID 5305). The standard rate needs no words: its percentage says it.</summary>
    private static string? TaxCategory(string? code) => code switch
    {
        null or "S" => null,
        "Z" => "zero rate",
        "E" => "exempt",
        "AE" => "reverse charge",
        "K" => "supply within the EU",
        "G" => "export outside the EU",
        "O" => "not subject to tax",
        _ => $"category {Shown(code)}",
    };

    public static string Tax(InvoiceTax tax) =>
        string.Join(", ", new[] { Percent(tax.Percent), TaxCategory(tax.Category) }.Where(p => p != null)) is { Length: > 0 } text ? $"Tax {text}" : "Tax";

    public static string? Percent(string? percent) =>
        percent == null ? null : InvoiceAmount.Parse(percent) is { } value ? value.ToString("0.####", CultureInfo.CurrentCulture) + " %" : Shown(percent);

    public static string? Quantity(string? quantity, string? unit) => quantity == null ? null
        : (InvoiceAmount.Parse(quantity) is { } value ? value.ToString("#,0.######", CultureInfo.CurrentCulture) : Shown(quantity))
            + (unit == null ? null : " " + Unit(unit));

    /// <summary>With as many decimals as the data has, and two at least.</summary>
    public static string? Amount(InvoiceAmount? amount, bool withCurrency = true)
    {
        if (amount == null)
            return null;
        var text = amount.Value is { } value ? value.ToString("#,0.00######", CultureInfo.CurrentCulture) : Shown(amount.Written);
        return withCurrency && amount.Currency != null ? $"{text} {Shown(amount.Currency)}" : text;
    }

    public static string? Date(InvoiceDate? date) =>
        date?.Value?.ToString("d", CultureInfo.CurrentCulture) ?? (date == null ? null : Shown(date.Written));

    /// <summary>In groups of four, as banks print it.</summary>
    public static string Account(InvoiceAccount account) => account.IsIban ? Iban(account.Account) : Shown(account.Account);

    public static string Iban(string iban) => string.Join(' ', Shown(iban).Where(c => !char.IsWhiteSpace(c)).Chunk(4).Select(c => new string(c)));

    public static string Label(InvoiceValue value) => value switch
    {
        InvoiceValue.Number => "Invoice number",
        InvoiceValue.Issued => "Invoice date",
        InvoiceValue.NetTotal => "Total without tax",
        InvoiceValue.TaxTotal => "Total tax",
        InvoiceValue.GrandTotal => "Total with tax",
        InvoiceValue.DueTotal => "Amount to pay",
        _ => "Bank account",
    };

    /// <summary>What the data says for a compared value.</summary>
    public static string InData(InvoiceComparedValue value, InvoiceData invoice) => value.Value switch
    {
        InvoiceValue.Issued => Date(invoice.Issued)!,
        InvoiceValue.NetTotal => Amount(invoice.NetTotal)!,
        InvoiceValue.TaxTotal => Amount(invoice.TaxTotal)!,
        InvoiceValue.GrandTotal => Amount(invoice.GrandTotal)!,
        InvoiceValue.DueTotal => Amount(invoice.DueTotal)!,
        InvoiceValue.Account => invoice.Accounts.FirstOrDefault(a => a.Account == value.InData) is { } account ? Account(account) : Shown(value.InData),
        _ => Shown(value.InData),
    };

    public static string OnPage(InvoiceComparedValue value) =>
        value.Value == InvoiceValue.Account ? string.Join(", ", value.OnPage!.Split(", ").Select(Iban)) : Shown(value.OnPage!);

    /// <summary>"a, b and c".</summary>
    public static string List(IReadOnlyList<string> items) =>
        items.Count < 2 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

    public static string Shown(string text) => UnicodeTextSafety.EscapeForDisplay(text);
}
