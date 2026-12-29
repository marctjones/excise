using System.Globalization;
using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// #2030 (XFA Phase 3 S3): the declarative validation tests of a field or exclusion group (XFA 3.3
/// p381-386), as hints the form overlay shows and warnings it gives after a value is stored. A
/// <c>scriptTest</c> runs after a fill (#2690, <see cref="XfaEventScripts.Checks"/>), and nothing here refuses a value or a save: the spec recommends an interactive application let
/// the user leave a field with an invalid value (p383), and blocking a save is the application's choice
/// (p384), which excise does not make.
/// </summary>
/// <remarks>
/// Spec defaults, each pinned by a fixture that omits the attribute (XfaValidationTests):
/// <list type="bullet">
/// <item><c>nullTest</c> defaults to <c>disabled</c> (p881), and the test does not apply when the
/// template gives the object a default value (p381).</item>
/// <item><c>formatTest</c> defaults to <c>warning</c> (p880); it applies only when the
/// <c>validate</c> element has a <c>picture</c>.</item>
/// <item>The datatype test is implied by a restrictive value type (<c>integer</c>, <c>float</c>,
/// <c>decimal</c>) on the field's <c>value</c>, with error severity (p386); there is no attribute.</item>
/// </list>
/// A message the form designer wrote for a test (<c>validate/message/text[@name]</c>, p383) is used
/// in place of excise's own; it is document text, so callers escape it for display.
/// </remarks>
internal static class XfaValidation
{
    /// <summary>The hints for <paramref name="info"/>, one short line each; empty when it has no test.</summary>
    public static IReadOnlyList<string> Hints(XfaFieldInfo info)
    {
        var hints = new List<string>();
        var element = info.Node.Element;
        var validate = element.Child("validate");

        switch (NullTest(info))
        {
            case "error":
                hints.Add(Message(validate, "nullTest") ?? "Required.");
                break;
            case "warning":
                hints.Add(Message(validate, "nullTest") ?? "Recommended: the form asks for a value.");
                break;
        }

        if (info.Node.Kind == XfaNodeKind.Field)
        {
            switch (DataType(element))
            {
                case "integer":
                    hints.Add("A whole number.");
                    break;
                case "float" or "decimal":
                    hints.Add($"A number, for example {XfaTypedValue.NumberExample(element)}.");
                    break;
            }

            if (info.UiKind == "dateTimeEdit" && element.Child("value")?.Child("date") != null)
                hints.Add(XfaTypedValue.DateStyle(element) is { } style && style != "YYYY-MM-DD"
                    ? $"A date: {style} or YYYY-MM-DD."
                    : "A date: YYYY-MM-DD.");

            if (FormatPicture(info) is { } format)
                hints.Add(Message(validate, "formatTest") ?? $"Should match the picture {format}.");
        }

        return hints;
    }

    /// <summary>
    /// The tests <paramref name="value"/> fails, one line each; empty when it passes or the object has
    /// no test excise can evaluate. <paramref name="value"/> is what the user gave the field (raw, as
    /// decision 8 keeps the editor).
    /// </summary>
    public static IReadOnlyList<string> Problems(XfaFieldInfo info, string? value)
    {
        var problems = new List<string>();
        var element = info.Node.Element;
        var validate = element.Child("validate");
        bool empty = string.IsNullOrEmpty(value)
            || (info.UiKind is "exclGroup" or "checkButton" && (value == "Off" || value == info.OffValue));

        // p381: the null test runs first, and a failure may end the remaining tests.
        if (empty)
        {
            if (NullTest(info) is "error" or "warning")
                problems.Add(Message(validate, "nullTest") ?? "The form asks for a value here.");
            return problems;
        }
        if (info.Node.Kind != XfaNodeKind.Field)
            return problems;

        var text = value!;
        switch (DataType(element))
        {
            case "integer" when !IsInteger(text):
                problems.Add("The form expects a whole number here.");
                break;
            case "float" or "decimal" when !IsNumber(text):
                problems.Add("The form expects a number here.");
                break;
        }

        // p382: the picture must format the (canonical) value; a value already written in the picture's form
        // passes too. A picture the engine cannot apply (#2019) stays a hint.
        var locales = XfaLocaleSet.Of(element);
        var locale = XfaFieldPictures.Locale(element);
        if (FormatPicture(info) is { } format
            && XfaPicture.Parse(format, XfaFieldPictures.ImpliedCategory(element)) is { IsSupported: true } picture
            && !picture.TryFormat(text, locales, locale, out _)
            && !picture.TryParse(text, locales, locale, out _))
        {
            problems.Add(Message(validate, "formatTest") ?? $"The value does not match the picture {format}.");
        }

        return problems;
    }

    /// <summary><c>nullTest</c>, or <c>disabled</c> when it does not apply (no validate, a template default).</summary>
    private static string NullTest(XfaFieldInfo info)
    {
        var element = info.Node.Element;
        if (info.Node.Scripted[XfaScriptProperty.NullTest] is { } scripted)
            return scripted;
        var test = element.Child("validate").AttrOr("nullTest", "disabled");
        if (test == "disabled")
            return test;
        // p381: "This test is not applicable if the template provides a default value."
        if (element.Child("value") is { } templateValue && templateValue.Elements().Any(e => e.Value.Length > 0))
            return "disabled";
        return test;
    }

    /// <summary>The restrictive value type (<c>integer</c>, <c>float</c>, <c>decimal</c>); null otherwise.</summary>
    internal static string? DataType(XElement element)
    {
        var value = element.Child("value");
        if (value == null)
            return null;
        foreach (var kind in new[] { "integer", "float", "decimal" })
        {
            if (value.Child(kind) != null)
                return kind;
        }
        return null;
    }

    /// <summary>The <c>validate</c> picture when the format test is on (default <c>warning</c>, p880).</summary>
    private static string? FormatPicture(XfaFieldInfo info)
    {
        var validate = info.Node.Element.Child("validate");
        if (validate == null || validate.AttrOr("formatTest", "warning") == "disabled")
            return null;
        return validate.Child("picture")?.Value.Trim() is { Length: > 0 } picture ? picture : null;
    }

    /// <summary>The designer's message for <paramref name="test"/> (p383); null when there is none.</summary>
    internal static string? Message(XElement? validate, string test)
    {
        var text = validate?.Child("message")?.ChildrenNamed("text")
            .FirstOrDefault(t => t.Attr("name") == test)?.Value;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool IsInteger(string text)
    {
        int i = text.Length > 0 && (text[0] == '-' || text[0] == '+') ? 1 : 0;
        return i < text.Length && text[i..].All(char.IsAsciiDigit);
    }

    private static bool IsNumber(string text)
        => double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);
}
