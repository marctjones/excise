using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Forms whose fields carry the scripts Acrobat's form editor writes (#2369). Every field is a
/// single-line text field on one page, with its script calls in <c>/AA</c>.
/// </summary>
internal static class FormScriptFixtures
{
    internal sealed record Field(string Name, string? Format = null, string? Keystroke = null, string? Validate = null,
        string? Calculate = null, string? Value = null, bool ReadOnly = false);

    private const string Usd = "(2, 0, 0, 0, \"$\", true);";

    private static Field Money(string name, string? calculate = null, string? value = null) =>
        new(name, "AFNumber_Format" + Usd, "AFNumber_Keystroke" + Usd, Calculate: calculate, Value: value, ReadOnly: calculate != null);

    private static Field Plain(string name) =>
        new(name, "AFNumber_Format(0, 1, 0, 0, \"\", true);", "AFNumber_Keystroke(0, 1, 0, 0, \"\", true);");

    /// <summary>
    /// An expense report: two lines of quantity by price, a subtotal, a tax rate, and a total whose own inputs
    /// are calculated, so only <c>/CO</c> order gives the right answer.
    /// </summary>
    internal static readonly Field[] ExpenseReport =
    [
        new("Date", "AFDate_FormatEx(\"mm/dd/yyyy\");", "AFDate_KeystrokeEx(\"mm/dd/yyyy\");"),
        new("Phone", "AFSpecial_Format(2);", "AFSpecial_Keystroke(2);"),
        Plain("Qty1"),
        Money("Price1"),
        Money("Amount1", "AFSimple_Calculate(\"PRD\", new Array (\"Qty1\", \"Price1\"));"),
        Plain("Qty2"),
        Money("Price2"),
        Money("Amount2", "AFSimple_Calculate(\"PRD\", new Array (\"Qty2\", \"Price2\"));"),
        Money("Subtotal", "AFSimple_Calculate(\"SUM\", new Array (\"Amount1\", \"Amount2\"));"),
        new("Rate", "AFPercent_Format(2, 0);", "AFPercent_Keystroke(2, 0);", "AFRange_Validate(true, 0, true, 0.25);"),
        Money("Tax", "AFSimple_Calculate(\"PRD\", new Array (\"Subtotal\", \"Rate\"));"),
        Money("Total", "AFSimple_Calculate(\"SUM\", new Array (\"Subtotal\", \"Tax\"));"),
        new("Note"),
    ];

    /// <summary>A timesheet whose totals name a group of fields ("Hours" for Hours.Mon ... Hours.Wed).</summary>
    internal static readonly Field[] Timesheet =
    [
        new("Hours.Mon"),
        new("Hours.Tue"),
        new("Hours.Wed"),
        new("Sum", Calculate: "AFSimple_Calculate(\"SUM\", \"Hours\");"),
        new("Average", Calculate: "AFSimple_Calculate(\"AVG\", [\"Hours\"]);"),
        new("Least", Calculate: "AFSimple_Calculate('MIN', new Array('Hours.Mon', 'Hours.Tue', 'Hours.Wed'))"),
        new("Most", Calculate: "/* longest day */ AFSimple_Calculate(\"MAX\", new Array(\"Hours\", \"NoSuchField\"));"),
    ];

    /// <summary>Build a form of <paramref name="fields"/>; the calculated ones are calculated in the order listed.</summary>
    internal static byte[] Build(params Field[] fields)
    {
        // 1 catalog, 2 pages, 3 page, 4 font, 5 form, then one object per terminal field and per group.
        var objects = new List<string>(new string[5]);
        var roots = new List<string>();
        var widgets = new List<string>();
        var calculated = new List<string>();
        var groups = new Dictionary<string, (int Number, List<string> Kids)>();
        var y = 760;
        foreach (var field in fields)
        {
            var dot = field.Name.IndexOf('.');
            var parent = "";
            List<string> siblings = roots;
            if (dot > 0)
            {
                var name = field.Name[..dot];
                if (!groups.TryGetValue(name, out var group))
                {
                    objects.Add("");
                    groups[name] = group = (objects.Count, []);
                    roots.Add($"{group.Number} 0 R");
                }
                parent = $"/Parent {group.Number} 0 R ";
                siblings = group.Kids;
            }
            y -= 30;
            objects.Add($"<< /Type /Annot /Subtype /Widget /F 4 /P 3 0 R /FT /Tx /Rect [100 {y} 300 {y + 20}] {parent}"
                + $"/T ({field.Name[(dot + 1)..]}) /DA (/Helv 12 Tf 0 g) {(field.ReadOnly ? "/Ff 1 " : "")}"
                + $"{(field.Value == null ? "" : $"/V ({field.Value}) ")}/AA << {Action("F", field.Format)}{Action("K", field.Keystroke)}"
                + $"{Action("V", field.Validate)}{Action("C", field.Calculate)}>> >>");
            var reference = $"{objects.Count} 0 R";
            siblings.Add(reference);
            widgets.Add(reference);
            if (field.Calculate != null)
                calculated.Add(reference);
        }
        foreach (var (name, (number, kids)) in groups)
            objects[number - 1] = $"<< /T ({name}) /Kids [{string.Join(' ', kids)}] >>";
        objects[0] = "<< /Type /Catalog /Pages 2 0 R /AcroForm 5 0 R >>";
        objects[1] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
        objects[2] = $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [{string.Join(' ', widgets)}] >>";
        objects[3] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
        objects[4] = $"<< /Fields [{string.Join(' ', roots)}] /CO [{string.Join(' ', calculated)}] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 4 0 R >> >> >>";

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length); // Latin-1 only: one char is one byte
            pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());

        static string Action(string trigger, string? script) => script == null
            ? ""
            : $"/{trigger} << /S /JavaScript /JS ({string.Concat(script.Select(c => c is '(' or ')' or '\\' ? "\\" + c : c.ToString()))}) >> ";
    }
}
