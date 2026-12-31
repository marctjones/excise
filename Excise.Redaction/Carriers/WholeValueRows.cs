namespace Excise.Redaction.Carriers;

/// <summary>The report rows for link addresses, internal names and scripts that were removed whole.</summary>
internal static class WholeValueRows
{
    private const int MaxPlaces = 20;

    private static readonly (RedactionCarriers Carrier, string Feature)[] Features =
    [
        (RedactionCarriers.ActionUris, "link address(es) removed whole"),
        (RedactionCarriers.NameTreeKeys, "destination or other internal name(s) replaced"),
        (RedactionCarriers.FormFields, "form field name(s) or button value(s) replaced"),
        (RedactionCarriers.Annotations, "internal name(s) of comments removed"),
        (RedactionCarriers.StructTree, "tag name(s) or other internal name(s) of the document structure replaced or removed"),
        (RedactionCarriers.JavaScript, "script(s) removed whole"),
    ];

    /// <summary>
    /// One row per kind, naming each place. The removed value itself is never named: it held the redacted text.
    /// </summary>
    internal static IEnumerable<RedactedFeatureRemoval> Of(IReadOnlyList<CarrierScrubOutcome> outcomes)
    {
        foreach (var (carrier, feature) in Features)
        {
            var places = outcomes.SelectMany(o => o.Carriers).Where(row => row.Carrier == carrier)
                .SelectMany(row => row.RemovedWhole).ToList();
            if (places.Count == 0) continue;
            var named = places.GroupBy(place => place)
                .Select(same => same.Count() == 1 ? same.Key : $"{same.Key} ({same.Count()} times)").ToList();
            var more = named.Count > MaxPlaces ? $" and {named.Count - MaxPlaces} more" : "";
            yield return new RedactedFeatureRemoval(feature, places.Count,
                $"each held the redacted text, and the rest of it could show which word was cut: {string.Join(", ", named.Take(MaxPlaces))}{more}");
        }
    }
}
