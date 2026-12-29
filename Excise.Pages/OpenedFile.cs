using System.Text.Json;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Signatures;

namespace Excise.Pages;

/// <summary>
/// The file that was opened, and the list of changes that holds now. The bytes never change: a list is applied to
/// the file as it was opened, and the document with it takes the place of the one before only when all of it worked.
/// </summary>
internal sealed class OpenedFile(byte[] original, PdfDocument document) : IDisposable
{
    // Asked of the document as it was opened, before any change: the first question is PageOpen's.
    private readonly Lazy<bool> _isSigned = new(() => IsSignedIn(document), LazyThreadSafetyMode.PublicationOnly);
    private bool? _canChange;
    private Marks _marks = new(document);
    private List<(string Text, int Page)> _applied = [];
    /// <summary>A change broke off half-way, and the changes that hold could not be applied again.</summary>
    private bool _isUnsure;

    internal static OpenedFile Open(byte[] original, string? password)
    {
#pragma warning disable CA2000 // The opened file owns it
        var document = PdfDocument.Open(original, new PdfOpenOptions { UserPassword = password });
#pragma warning restore CA2000
        try
        {
            return new OpenedFile(original, document);
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    internal byte[] Original => original;

    internal PdfDocument Document => _marks.Document;

    internal Marks Marks => _marks;

    internal IReadOnlyList<(double Width, double Height)> Sizes { get; set; } = [];

    internal IReadOnlyList<string>? Labels { get; set; }

    internal bool HasChanges => _applied.Count > 0 || _isUnsure;

    /// <summary>What becomes of the signatures in the file when it is saved. A signed file takes no changes yet.</summary>
    internal string Signatures => _isSigned.Value ? "kept" : "none";

    /// <summary>
    /// Whether the file takes changes. Not yet with a password, because writing it anew would lose its owner's, and
    /// not yet with a signature, which that would break. The pages of a dynamic XFA form are laid out by Excise and
    /// not in the file, and pages found by a scan can't be saved.
    /// </summary>
    internal bool CanChange => _canChange ??=
        !document.IsEncrypted && !_isSigned.Value && document.XfaFillSession == null && !document.Pages.RecoveredByScan;

    /// <summary>Put <paramref name="changes"/> in the place of the list before.</summary>
    /// <returns>The pages that are no longer as they were, from 0.</returns>
    /// <exception cref="ChangeRefusedException">One of them can't be made. The list before still holds.</exception>
    internal SortedSet<int> Change(IReadOnlyList<JsonElement> changes)
    {
        var texts = changes.Select(change => change.GetRawText()).ToList();
        var same = 0;
        while (same < texts.Count && same < _applied.Count && texts[same] == _applied[same].Text)
            same++;

        if (_isUnsure || same < _applied.Count)
        {
            var (marks, applied) = FromTheStart(texts, changes);
            var changed = new SortedSet<int>(_applied.Skip(same).Concat(applied.Skip(same)).Select(change => change.Page));
            Replace(marks, applied);
            return changed;
        }

        var added = new List<(string Text, int Page)>();
        try
        {
            for (var i = same; i < changes.Count; i++)
                added.Add((texts[i], ApplyOne(_marks, changes[i], i)));
        }
        catch (Exception ex)
        {
            if (added.Count > 0 || ex is not ChangeRefusedException { LeftAsItWas: true })
                GoBack();
            throw;
        }
        _applied.AddRange(added);
        return new SortedSet<int>(added.Select(change => change.Page));
    }

    public void Dispose() => _marks.Document.Dispose();

    /// <summary>The changes that hold, applied again after some of a longer list went into the document.</summary>
    private void GoBack()
    {
        _isUnsure = true;
        var texts = _applied.Select(change => change.Text).ToList();
        var (marks, applied) = FromTheStart(texts, texts.Select(Parse).ToList());
        Replace(marks, applied);
    }

    private static JsonElement Parse(string text)
    {
        using var json = JsonDocument.Parse(text);
        return json.RootElement.Clone();
    }

    private void Replace(Marks marks, List<(string Text, int Page)> applied)
    {
        _marks.Document.Dispose();
        _marks = marks;
        _applied = applied;
        _isUnsure = false;
    }

    private (Marks Marks, List<(string Text, int Page)> Applied) FromTheStart(List<string> texts, IReadOnlyList<JsonElement> changes)
    {
#pragma warning disable CA2000 // Its marks own it, and Dispose lets it go
        var document = PdfDocument.Open(original);
#pragma warning restore CA2000
        try
        {
            var marks = new Marks(document);
            var applied = new List<(string, int)>(changes.Count);
            for (var i = 0; i < changes.Count; i++)
                applied.Add((texts[i], ApplyOne(marks, changes[i], i)));
            return (marks, applied);
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static int ApplyOne(Marks marks, JsonElement change, int number)
    {
        try
        {
            return PageChange.Apply(marks, new PageQuestion(change));
        }
        catch (ChangeRefusedException ex)
        {
            throw new ChangeRefusedException(ex.Why, ex) { Change = number, LeftAsItWas = true };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ChangeRefusedException(null, ex) { Change = number };
        }
    }

    private static bool IsSignedIn(PdfDocument document) =>
        document.Catalog.ContainsKey("Perms") || SigningRules.For(document).Signers.Count > 0;
}

/// <summary>A change in the list can't be made.</summary>
/// <param name="why">One of the reasons in docs/PDF.md, or null.</param>
internal sealed class ChangeRefusedException(string? why, Exception? inner = null) : Exception(why ?? inner?.Message, inner)
{
    internal string? Why => why;

    /// <summary>Its place in the list.</summary>
    internal int Change { get; init; }

    /// <summary>It was refused before anything of it went into the document.</summary>
    internal bool LeftAsItWas { get; init; }
}
