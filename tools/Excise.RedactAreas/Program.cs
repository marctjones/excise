using System.Globalization;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction;

// Redacts rectangles, as drawing a box in the app does. For bench/redaction-quality; the command line of Excise
// only takes text. One area for each page,left,bottom,right,top in points on the unrotated page.
if (args.Length < 4)
{
    Console.Error.WriteLine("usage: excise-redact-areas <in.pdf> <out.pdf> standard|maximum <page,l,b,r,t>...");
    return 2;
}

var options = RedactionOptions.ForProfile(args[2] == "maximum" ? RedactionProfile.Maximum : RedactionProfile.Standard);
var areas = args.Skip(3)
    .Select(text => text.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray())
    .Select(v => (Page: (int)v[0], Area: new PdfRectangle(v[1], v[2], v[3], v[4])))
    .ToList();

using var document = PdfDocument.Open(args[0]);
foreach (var page in areas.GroupBy(a => a.Page))
{
    foreach (var carrier in document.GetPage(page.Key).RedactAreasWithReport(page.Select(a => a.Area), options).Carriers)
        if (!carrier.Scrubbed)
            Console.WriteLine($"NOT REMOVED {carrier.Carrier}: {carrier.RefusedReason}");
}

// The app runs this step before it saves, and shows its warnings.
var request = RedactedCopySafetyRequest.ForAreas(
    areas.Select(a => new RedactedCopySafetyArea(a.Page, PdfPageRect.FromContentPoints(a.Page, a.Area), "")).ToList(), options);
var report = RedactedCopySafetyPolicy.Evaluate(document, request);
foreach (var removal in report.Removals)
    Console.WriteLine($"REMOVED {removal.Count} x {removal.Feature}");
foreach (var warning in report.Warnings)
    Console.WriteLine($"WARNING {warning}");
document.Save(args[1]);
return 0;
