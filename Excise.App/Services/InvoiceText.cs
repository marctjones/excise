using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Interchange.Invoices;
using Excise.Objects.Primitives;

namespace Excise.App.Services;

/// <summary>Invoice data in words and in the reader's own way of writing amounts and dates (#2762).</summary>
internal static class InvoiceText
{
    /// <summary>The kind of document, from its UNTDID 1001 code.</summary>
    public static string Kind(string? typeCode) => typeCode switch
    {
        "381" => Strings.CreditNote,
        "384" => Strings.CorrectedInvoice,
        "389" => Strings.SelfBilledInvoice,
        "261" => Strings.SelfBilledCreditNote,
        "326" or "875" => Strings.PartialInvoice,
        "876" => Strings.PartialFinalInvoice,
        "877" => Strings.FinalInvoice,
        "386" => Strings.PrepaymentInvoice,
        null or "380" => Strings.Invoice,
        _ => UiText.Format(Strings.InvoiceType, Shown(typeCode)),
    };

    /// <summary>The units invoices use most, from UN/ECE Recommendation 20; any other is shown as its code.</summary>
    private static string Unit(string code) => code switch
    {
        "C62" or "H87" or "EA" or "NAR" or "PCE" or "XPP" => Strings.Pcs,
        "HUR" => "h",
        "MIN" => Strings.Min,
        "DAY" => Strings.Days,
        "WEE" => "weeks",
        "MON" => Strings.Months,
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
        "LS" => Strings.LumpSum,
        "SET" => Strings.Sets,
        "P1" => "%",
        _ => Shown(code),
    };

    /// <summary>The kind of tax (UNTDID 5305). The standard rate needs no words: its percentage says it.</summary>
    private static string? TaxCategory(string? code) => code switch
    {
        null or "S" => null,
        "Z" => Strings.ZeroRate,
        "E" => Strings.Exempt,
        "AE" => Strings.ReverseCharge,
        "K" => Strings.SupplyWithinTheEU,
        "G" => Strings.ExportOutsideTheEU,
        "O" => Strings.NotSubjectToTax,
        _ => UiText.Format(Strings.Category, Shown(code)),
    };

    public static string Tax(InvoiceTax tax) =>
        string.Join(", ", new[] { Percent(tax.Percent), TaxCategory(tax.Category) }.Where(p => p != null)) is { Length: > 0 } text ? UiText.Format(Strings.Tax, text) : Strings.Tax2;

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
        InvoiceValue.Number => Strings.InvoiceNumber,
        InvoiceValue.Issued => Strings.InvoiceDate,
        InvoiceValue.NetTotal => Strings.TotalWithoutTax,
        InvoiceValue.TaxTotal => Strings.TotalTax,
        InvoiceValue.GrandTotal => Strings.TotalWithTax,
        InvoiceValue.DueTotal => Strings.AmountToPay,
        _ => Strings.BankAccount,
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

    public static string Shown(string text) => UnicodeTextSafety.EscapeForDisplay(text);
}
