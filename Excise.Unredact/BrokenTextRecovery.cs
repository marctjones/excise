using Excise.Content.Text;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// Finds text in a file that was visibly broken by cutting a word out of it, and suggests the word: in link addresses,
/// scripts, the names of fields and destinations, and attached data files. The suggestions come from the file itself
/// and from the names JavaScript and Acrobat have.
/// </summary>
internal static class BrokenTextRecovery
{
    /// <summary>Reported per kind at most.</summary>
    private const int MaxPerKind = 100;

    /// <param name="texts">What <see cref="CarrierTextRecovery"/> reads for this search.</param>
    /// <param name="incomplete">Told when a part of the file could not be read.</param>
    internal static IReadOnlyList<BrokenText> Scan(
        PdfDocument document, IReadOnlyList<CarrierTextRecovery.CarrierText> texts, Action<string> incomplete, CancellationToken cancellationToken)
    {
        var found = new List<BrokenText>();

        var scripts = texts.Where(t => IsScript(t.Carrier)).Select(t => new BrokenScripts.Script(t.Text, t.PageNumber)).ToList();
        var data = texts.Where(t => t.Carrier.EndsWith("payload (text)", StringComparison.Ordinal)).ToList();
        var links = texts.Where(t => t.Carrier.StartsWith("action /URI", StringComparison.Ordinal))
            .Select(t => new BrokenLinks.Link(t.Text, t.PageNumber, () => TextOn(document, t))).ToList();

        Part("links", () => BrokenLinks.Find(links, new(() => WrittenAddresses(document, data.Concat(texts.Where(t => IsScript(t.Carrier))), cancellationToken))));
        Part("scripts", () => BrokenScripts.Find(scripts, FieldNames(document), cancellationToken));
        Part("names", () => BrokenNames.Find(Names(document, data)));
        Part("destinations", () => AlmostDestinations(document));
        Part("attached data", () => data.SelectMany(t => BrokenData.Find(t.Text, t.PageNumber)));
        return found;

        void Part(string name, Func<IEnumerable<BrokenText>> find)
        {
            try
            {
                found.AddRange(find().DistinctBy(b => (b.Kind, b.Shown, b.Reason)).Take(MaxPerKind));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                incomplete($"{name}: {ex.GetType().Name}");
            }
        }
    }

    private static bool IsScript(string carrier) =>
        carrier.StartsWith("JavaScript", StringComparison.Ordinal) || carrier == CarrierTextRecovery.XfaScriptCarrier;

    /// <summary>The words the page shows inside a link, then those of its description.</summary>
    private static IReadOnlyList<string> TextOn(PdfDocument document, CarrierTextRecovery.CarrierText link)
    {
        if (link.PageNumber < 1 || link.Area is not { } area) return [];
        var page = document.GetPage(link.PageNumber);
        var letters = page.Letters.Where(letter =>
        {
            var box = letter.GlyphRectangle.Normalize();
            var (x, y) = ((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
            return x >= area.Left && x <= area.Right && y >= area.Bottom && y <= area.Top;
        }).ToList();
        var descriptions = (page.Dictionary.ResolveArray(document, "Annots") ?? []).Select(annotation => document.Resolve(annotation))
            .OfType<PdfDictionary>().Where(annotation => CarrierTextRecovery.RectOf(document, annotation) == area)
            .Select(annotation => TextOf(document, annotation, "Contents"));
        return BrokenText.WordsOf(string.Join(' ', TextExtractor.BuildWords(letters).Select(word => word.Text).Concat(descriptions)));
    }

    private static IReadOnlyList<string> WrittenAddresses(
        PdfDocument document, IEnumerable<CarrierTextRecovery.CarrierText> texts, CancellationToken cancellationToken)
    {
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in texts) Add(text.Text);
        for (var page = 1; page <= document.PageCount; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Add(string.Join(' ', TextExtractor.BuildWords(document.GetPage(page).Letters).Select(word => word.Text)));
        }
        return [.. addresses];

        void Add(string text)
        {
            foreach (System.Text.RegularExpressions.Match match in BrokenLinks.Address().Matches(text))
                addresses.Add(match.Value.TrimEnd('.', ',', ';', ':'));
        }
    }

    // ── Names ─────────────────────────────────────────────────────────

    private static HashSet<string> FieldNames(PdfDocument document) =>
        FieldTree.Walk(document).Select(node => node.FullName).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal);

    private static List<BrokenNames.Name> Names(PdfDocument document, IEnumerable<CarrierTextRecovery.CarrierText> data)
    {
        var titles = PdfOutlineParser.AllItems(document)
            .Select(item => (Name: DestinationOf(document, item), Title: TextOf(document, item, "Title")))
            .Where(item => item.Name != null).DistinctBy(item => item.Name).ToDictionary(item => item.Name!, item => item.Title);
        return
        [
            .. FieldTree.Walk(document).Where(node => node.PartialName is { Length: > 0 })
                .Select(node => new BrokenNames.Name(node.PartialName!, "field name", 0, TextOf(document, node.Field, "TU"))),
            .. Destinations(document).Select(name => new BrokenNames.Name(name, "destination name", 0, titles.GetValueOrDefault(name))),
            .. data.SelectMany(file => BrokenData.NamesIn(file.Text)).Select(name => new BrokenNames.Name(name, "attached data", 0, null)),
        ];
    }

    private static HashSet<string> Destinations(PdfDocument document)
    {
        var tree = document.Catalog.ResolveDictionary(document, "Names")?.ResolveDictionary(document, "Dests");
        var names = PdfNameTree.KeyTexts(document, tree);
        names.UnionWith(document.Catalog.ResolveDictionary(document, "Dests")?.Keys.Select(key => key.Value) ?? []);
        return names;
    }

    /// <summary>Jumps to a destination that does not exist, where one that does has almost the same name.</summary>
    private static IEnumerable<BrokenText> AlmostDestinations(PdfDocument document)
    {
        var names = Destinations(document);
        if (names.Count == 0) yield break;
        var jumps = PdfOutlineParser.AllItems(document).Select(item => (Name: DestinationOf(document, item), Page: 0));
        for (var page = 1; page <= document.PageCount; page++)
        {
            var number = page;
            jumps = jumps.Concat((document.GetPage(page).Dictionary.ResolveArray(document, "Annots") ?? [])
                .Select(annotation => document.Resolve(annotation)).OfType<PdfDictionary>()
                .Select(annotation => (DestinationOf(document, annotation), number)));
        }

        foreach (var (name, page) in jumps.Where(jump => jump.Name != null && !names.Contains(jump.Name)).DistinctBy(jump => jump.Name).Take(MaxPerKind))
            foreach (var other in names)
            {
                if (BrokenText.MissingPart(name!, other) is { } inJump)
                    yield return new BrokenText("link", page, BrokenText.Around(name!, inJump.At),
                        $"it leads nowhere; a destination is called \"{other}\"", [inJump.Word]);
                else if (BrokenText.MissingPart(other, name!) is { } inName)
                    yield return new BrokenText("destination name", 0, BrokenText.Around(other, inName.At),
                        $"a link leads to \"{name}\", which does not exist", [inName.Word]);
            }
    }

    /// <summary>The destination a link or bookmark names, or null when it has a place or does something else.</summary>
    private static string? DestinationOf(PdfDocument document, PdfDictionary item)
    {
        var target = item.GetOptional("Dest")
            ?? (item.ResolveDictionary(document, "A") is { } action && action.ResolveName(document, "S") == "GoTo" ? action.GetOptional("D") : null);
        return target == null ? null : document.Resolve(target) switch
        {
            PdfString text => text.Value,
            PdfName name => name.Value,
            _ => null,
        };
    }

    private static string? TextOf(PdfDocument document, PdfDictionary dictionary, string key) =>
        dictionary.GetOptional(key) is { } value && document.Resolve(value) is PdfString text ? text.Value : null;
}
