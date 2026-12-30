using System.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Annotations;

/// <summary>Draws the appearance of an annotation, form fields included, into its page.</summary>
internal static class AnnotationStamp
{
    /// <summary>
    /// Stamp each widget's normal appearance (by <c>/AS</c> for a state dictionary) into the page
    /// content at its <c>/Rect</c>, with the same §12.5.5 mapping a pushbutton gets in
    /// a flattened form. The widgets themselves are left to the caller. Used to bake generated
    /// XFA widgets into their page before redaction (#2028, decision 17), and to fix signature pictures in
    /// place (#2589).
    /// </summary>
    internal static void Stamp(PdfDocument document, PdfPage page, IReadOnlyList<PdfDictionary> widgets)
    {
        if (widgets.Count == 0)
            return;
        var sb = ClosedOffContent(page);
        foreach (var widget in widgets)
        {
            if (widget.ResolveArray(document, "Rect").TryGetNumbers(document, 4, out var r))
            {
                var rect = new PdfRectangle(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3]));
                StampAppearance(document, page, sb, widget, rect);
            }
        }
        page.SetContentStreamBytes(Encoding.Latin1.GetBytes(sb.ToString()));
    }

    /// <summary>The page's content, ended so that nothing it leaves on changes what is drawn after it.</summary>
    internal static StringBuilder ClosedOffContent(PdfPage page)
    {
        PageContentIsolation.Isolate(page, always: true);
        var existing = page.GetContentStreamBytes();
        var sb = new StringBuilder(Encoding.Latin1.GetString(existing));
        if (existing.Length > 0 && existing[^1] != (byte)'\n') sb.Append('\n');
        return sb;
    }

    /// <summary>
    /// Stamp a widget's /AP /N form XObject into the page content, mapped
    /// onto the widget rectangle by the §12.5.5 algorithm: transform the
    /// appearance /BBox through its /Matrix, then scale/translate that
    /// bounding box onto /Rect. The raw /N entry (normally an indirect
    /// reference) goes into the page's XObject resources unchanged, so the
    /// stream is shared, not copied.
    /// </summary>
    /// <returns>Whether there was an appearance to stamp.</returns>
    internal static bool StampAppearance(
        PdfDocument document, PdfPage page, StringBuilder sb, PdfDictionary widget, PdfRectangle rect)
    {
        if (widget.ResolveDictionary(document, "AP") is not { } ap)
            return false;

        var rawAppearance = ap.GetOptional("N");
        var resolved = rawAppearance == null ? null : document.Resolve(rawAppearance);

        // /N may be a state subdictionary instead of a stream (checkbox-style
        // appearances). Pushbuttons normally carry a single stream; when a
        // state dict shows up anyway, follow /AS, else take the first entry.
        if (resolved is PdfDictionary states && resolved is not PdfStream)
        {
            var stateName = widget.ResolveName(document, "AS");
            rawAppearance = stateName != null ? states.GetOptional(stateName) : states.Values.FirstOrDefault();
            resolved = rawAppearance == null ? null : document.Resolve(rawAppearance);
        }

        if (resolved is not PdfStream appearance || rawAppearance == null)
            return false;

        // §12.5.5 Algorithm 8.1: the page draws `A cm`, then `Do` applies the form's /Matrix.
        if (!AppearanceMapping.TryMap(document, appearance, rect, out _, out var a))
            return false;
        // An annotation's appearance is drawn without /Subtype, a form XObject is not. Text without its own
        // fonts finds them in the form's /DR, which goes with the form.
        if (!appearance.ContainsKey("Subtype"))
            appearance.SetName("Subtype", "Form");
        if (!appearance.ContainsKey("Resources")
            && document.Catalog.ResolveDictionary(document, "AcroForm")?.GetOptional("DR") is { } formResources)
            appearance["Resources"] = formResources;
        var (sx, sy, ox, oy) = a;

        var name = AddXObjectResource(document, page, rawAppearance);

        sb.Append("q\n");
        sb.Append(PdfNumberFormatter.Format(sx)).Append(" 0 0 ")
          .Append(PdfNumberFormatter.Format(sy)).Append(' ')
          .Append(PdfNumberFormatter.Format(ox)).Append(' ')
          .Append(PdfNumberFormatter.Format(oy)).Append(" cm\n");
        sb.Append('/').Append(name).Append(" Do\n");
        sb.Append("Q\n");
        return true;
    }

    private static string AddXObjectResource(PdfDocument document, PdfPage page, PdfObject appearance)
    {
        var resources = page.Resources;
        if (resources == null)
        {
            resources = new PdfDictionary();
            page.Dictionary["Resources"] = resources;
        }

        if (resources.ResolveDictionary(document, "XObject") is not { } xobjects)
        {
            xobjects = new PdfDictionary();
            resources["XObject"] = xobjects;
        }

        var counter = 0;
        string name;
        do { name = $"FlatAP{counter++}"; } while (xobjects.ContainsKey(name));

        xobjects[name] = appearance;
        return name;
    }
}
