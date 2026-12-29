using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Safety;

/// <summary>
/// Follows everything a PDF can ask a reader to do (ISO 32000-2, 12.6): when it opens, when a page or comment is
/// shown, and when something is clicked. Excise does none of it by itself; other readers may.
/// </summary>
internal sealed class ActionCheck(
    PdfDocument document, SafetyFindings findings, AttachmentCheck attachments, CancellationToken cancellationToken)
{
    /// <summary>Longer chains of actions are not followed.</summary>
    private const int MaxChain = 200;

    /// <summary>Scripts are read this far, all together.</summary>
    private const int MaxScriptBytes = 16 * 1024 * 1024;

    // Triggers of a page or comment that need no click: shown, left, in view (12.6.3, tables 197 and 198).
    private static readonly string[] PageTriggers = ["O", "C"];
    private static readonly string[] CommentTriggers = ["PO", "PC", "PV", "PI"];

    private readonly HashSet<(PdfDictionary, bool)> _checked = [];
    private readonly HashSet<PdfDictionary> _chain = new(ReferenceEqualityComparer.Instance);
    private int _scriptBytes;

    /// <summary>Scripts that belong to the document, its pages, comments and fields.</summary>
    public int Scripts { get; private set; }

    public void Run()
    {
        var catalog = document.Catalog;
        // An array is a place to go to, not an action.
        Follow(catalog.GetOptional("OpenAction"), byItself: true, page: null);
        FollowTriggers(catalog, byItself: null, page: null);
        var names = catalog.ResolveDictionary(document, "Names");
        foreach (var (_, action) in PdfNameTree.Enumerate(document, names?.GetOptional("JavaScript")))
            Follow(action, byItself: true, page: null);
        Fields(catalog.ResolveDictionary(document, "AcroForm")?.GetOptional("Fields"));
        Bookmarks(catalog.ResolveDictionary(document, "Outlines"));

        for (var i = 0; i < document.Pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = document.Pages[i].Dictionary;
            FollowTriggers(page, PageTriggers, i + 1);
            attachments.OfPage(page, i + 1);
            if (page.ResolveArray(document, "Annots") is not { } comments)
                continue;
            foreach (var entry in comments)
                if (document.Resolve(entry) is PdfDictionary comment)
                {
                    Follow(comment.GetOptional("A"), byItself: false, i + 1);
                    FollowTriggers(comment, CommentTriggers, i + 1);
                    attachments.OfComment(comment, i + 1);
                }
        }
    }

    /// <param name="owner">What has the <c>/AA</c>.</param>
    /// <param name="byItself">The triggers that need no click; null for all.</param>
    /// <param name="page">The page it is on.</param>
    private void FollowTriggers(PdfDictionary owner, string[]? byItself, int? page)
    {
        if (owner.ResolveDictionary(document, "AA") is not { } triggers)
            return;
        foreach (var (trigger, action) in triggers)
            Follow(action, byItself == null || byItself.Contains(trigger.Value), page);
    }

    /// <summary>Fields above their boxes can hold actions that no page leads to.</summary>
    private void Fields(PdfObject? roots)
    {
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>((document.Resolve(roots ?? PdfNull.Instance) as PdfArray)?.Reverse() ?? []);
        while (pending.TryPop(out var entry))
        {
            if (document.Resolve(entry) is not PdfDictionary field || !seen.Add(field))
                continue;
            FollowTriggers(field, CommentTriggers, page: null);
            foreach (var kid in field.ResolveArray(document, "Kids") ?? new PdfArray())
                pending.Push(kid);
        }
    }

    private void Bookmarks(PdfDictionary? outlines)
    {
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        PushNext(outlines, "First");
        while (pending.TryPop(out var entry))
        {
            if (document.Resolve(entry) is not PdfDictionary bookmark)
                continue;
            // A bookmark has one place, so coming back to one is a circle.
            if (!seen.Add(bookmark))
            {
                findings.Add(SafetyFindingKind.BookmarkLoop);
                continue;
            }
            Follow(bookmark.GetOptional("A"), byItself: false, page: null);
            PushNext(bookmark, "Next");
            PushNext(bookmark, "First");
        }

        void PushNext(PdfDictionary? from, string key)
        {
            if (from?.GetOptional(key) is { } next)
                pending.Push(next);
        }
    }

    private void Follow(PdfObject? entry, bool byItself, int? page)
    {
        if (document.Resolve(entry ?? PdfNull.Instance) is not PdfDictionary action)
            return;
        if (_chain.Contains(action))
        {
            findings.Add(SafetyFindingKind.ActionLoop, page: page);
            return;
        }
        if (_chain.Count >= MaxChain || !_checked.Add((action, byItself)))
            return;

        Check(action, byItself, page);
        if (action.GetOptional("Next") is not { } next)
            return;
        _chain.Add(action);
        if (document.Resolve(next) is PdfArray several)
            foreach (var one in several)
                Follow(one, byItself, page);
        else
            Follow(next, byItself, page);
        _chain.Remove(action);
    }

    private void Check(PdfDictionary action, bool byItself, int? page)
    {
        switch (action.ResolveName(document, "S"))
        {
            case "Launch":
                Launch(action, byItself, page);
                break;
            case "URI":
                Outside(action.ResolveString(document, "URI"), byItself, page, isAddress: true);
                break;
            case "SubmitForm":
                Outside(OutsideName.OfFile(document, action.GetOptional("F")), byItself, page, isAddress: true);
                break;
            case "ImportData" or "GoToR" or "GoToE" or "Thread":
                Outside(OutsideName.OfFile(document, action.GetOptional("F")), byItself, page, isAddress: false);
                break;
            case "Rendition":
                var clip = action.ResolveDictionary(document, "R")?.ResolveDictionary(document, "C");
                if (OutsideName.OfFile(document, clip?.GetOptional("D")) is { } media && (OutsideName.IsAddress(media) || OutsideName.IsNetworkFile(media)))
                    Outside(media, byItself, page, isAddress: true);
                break;
        }
        // A rendition can carry a script too.
        if (action.GetOptional("JS") is { } script)
            Script(script, byItself, page);
    }

    private void Launch(PdfDictionary action, bool byItself, int? page)
    {
        var windows = action.ResolveDictionary(document, "Win");
        var name = OutsideName.OfFile(document, action.GetOptional("F")) ?? windows?.ResolveString(document, "F");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var parameters = windows?.ResolveString(document, "P");
        if (OutsideName.IsAddress(name))
            Outside(name, byItself, page, isAddress: true);
        else if (byItself)
            findings.Add(SafetyFindingKind.ProgramStartsByItself, $"{name} {parameters}", page);
        else if (OutsideName.IsProgram(name) || !string.IsNullOrWhiteSpace(parameters))
            findings.Add(SafetyFindingKind.LinkStartsProgram, $"{name} {parameters}", page);
        else
            findings.Add(SafetyFindingKind.LinksToFiles, page: page);
    }

    /// <summary>Something outside the document. Ordinary behind a click, also on an office's own network.</summary>
    private void Outside(string? name, bool byItself, int? page, bool isAddress)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (byItself)
            findings.Add(
                OutsideName.IsNetworkFile(name) ? SafetyFindingKind.NetworkFileByItself
                : isAddress || OutsideName.IsAddress(name) ? SafetyFindingKind.AddressContactedByItself
                : SafetyFindingKind.FileOpensByItself, name, page);
        else if (!OutsideName.IsAddress(name))
            findings.Add(SafetyFindingKind.LinksToFiles, page: page);
    }

    private void Script(PdfObject source, bool byItself, int? page)
    {
        Scripts++;
        var text = document.ResolveUndecoded(source) switch
        {
            PdfString literal => literal.Value,
            PdfStream stream when !stream.DecodesToMoreThan(MaxScriptBytes - _scriptBytes) => new PdfString(stream.DecodedDataOrEmpty).Value,
            _ => "",
        };
        if (text.Length > MaxScriptBytes - _scriptBytes)
            return;
        _scriptBytes += text.Length;
        if (ScriptCheck.FindAttack(text) is { } attack)
            findings.Add(SafetyFindingKind.AttackScript, attack, page);
        else if (byItself && ScriptCheck.FindActOutside(text) is { } act)
            findings.Add(SafetyFindingKind.ScriptActsByItself, act, page);
    }
}
