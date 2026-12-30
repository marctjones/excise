using System.Text.Json;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Core.Writing;
using Excise.Objects.Encryption;
using Excise.Objects.Parsing;
using Excise.Xfa;

namespace Excise.Pages;

/// <summary>
/// The file that was opened, and the list of changes that holds now. The bytes never change: a list is applied to
/// the file as it was opened, and the document with it takes the place of the one before only when all of it worked.
/// </summary>
internal sealed class OpenedFile(byte[] original, PdfDocument document, string? password) : IDisposable
{
    // Asked of the document as it was opened, before any change: the first question is PageOpen's.
    private readonly Lazy<SigningRules?> _rules = new(() => RulesOf(document), LazyThreadSafetyMode.PublicationOnly);
    private readonly PdfPermissions _permissions = document.Permissions;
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
            return new OpenedFile(original, document, password);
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

    /// <summary>What becomes of the signatures in the file when it is saved now.</summary>
    internal string Signatures =>
        _rules.Value == null ? "none" : !HasChanges || _marks.CanAppend ? "kept" : "broken";

    /// <summary>Whether words that were removed or replaced can still be read in the file when it is saved now.</summary>
    internal bool LeavesOldWords => HasChanges && _marks.CanAppend && _marks.TookWordsAway;

    /// <summary>
    /// Whether the file takes changes. Not yet when it asks for a password; one that is only restricted does.
    /// The pages of a dynamic XFA form are laid out by Excise and not in the file, and pages found by a scan can't
    /// be saved.
    /// </summary>
    internal bool CanChange => _canChange ??=
        OpensWithoutPassword() && document.XfaFillSession == null && !document.Pages.RecoveredByScan;

    /// <summary>
    /// Whether a copy without the restrictions can be saved: the file has some, also when the owner's password lifted
    /// them here.
    /// </summary>
    internal bool CanUnrestrict => document.IsEncrypted && CanChange
        && Enum.GetValues<DocumentAction>().Any(action => !_permissions.Allows(action));

    /// <summary>What becomes of the signatures in a copy without restrictions, which is always written anew.</summary>
    internal string SignaturesUnrestricted => _rules.Value == null ? "none" : "broken";

    /// <summary>Put <paramref name="changes"/> in the place of the list before.</summary>
    /// <returns>The pages that are no longer as they were, from 0.</returns>
    /// <exception cref="ChangeRefusedException">One of them can't be made. The list before still holds.</exception>
    internal SortedSet<int> Change(IReadOnlyList<JsonElement> changes)
    {
        var texts = changes.Select(change => change.GetRawText()).ToList();
        var same = 0;
        while (same < texts.Count && same < _applied.Count && texts[same] == _applied[same].Text)
            same++;

        // A file to add to is opened in another way than one to read, at its first change.
        if (_isUnsure || same < _applied.Count || (_applied.Count == 0 && _rules.Value is { AllowsComments: true } && !_marks.CanAppend))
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

    /// <summary>Write the file with the changes that hold: added to its end where that keeps its signatures.</summary>
    internal void Save(Stream output)
    {
        if (_marks.CanAppend)
            _marks.Append(output);
        else
            // Only what the document still uses, so what was removed or replaced is not in it.
            Document.Save(output, Document.GetReEncryptionOptions(Document.OpenedWithOwnerPassword ? password : null));
    }

    /// <summary>Write a copy with the changes that hold, without encryption and so without restrictions.</summary>
    internal void SaveUnrestricted(Stream output) => Document.Save(output);

    public void Dispose() => _marks.Dispose();

    private bool OpensWithoutPassword()
    {
        if (!document.IsEncrypted)
            return true;
        // Only its attachments are encrypted, and they stay locked.
        if (document.SecurityHandler == null)
            return false;
        if (string.IsNullOrEmpty(password))
            return true;
        try
        {
            using var withoutPassword = PdfDocument.Open(original);
            return true;
        }
        catch (PdfPasswordException)
        {
            return false;
        }
    }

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
        _marks.Dispose();
        _marks = marks;
        _applied = applied;
        _isUnsure = false;
    }

    private (Marks Marks, List<(string Text, int Page)> Applied) FromTheStart(List<string> texts, IReadOnlyList<JsonElement> changes)
    {
#pragma warning disable CA2000 // Dispose lets them go
        var marks = MarksOfTheOriginal();
#pragma warning restore CA2000
        try
        {
            var applied = new List<(string, int)>(changes.Count);
            for (var i = 0; i < changes.Count; i++)
                applied.Add((texts[i], ApplyOne(marks, changes[i], i)));
            return (marks, applied);
        }
        catch
        {
            marks.Dispose();
            throw;
        }
    }

#pragma warning disable CA2000 // The marks own them
    private Marks MarksOfTheOriginal()
    {
        if (_rules.Value is { AllowsComments: true } rules)
        {
            try
            {
                return new Marks(PdfIncrementalUpdate.Open(new MemoryStream(original, writable: false), allowRestricted: true), rules.IsLimited);
            }
            catch (CannotAppendException)
            {
                // Such as a damaged file. It can only be written anew, and "signatures" says what that does.
            }
        }
        return new Marks(PdfDocument.Open(original));
    }
#pragma warning restore CA2000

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

    /// <summary>What the signatures in the file allow, or null when it has none.</summary>
    private static SigningRules? RulesOf(PdfDocument document)
    {
        var rules = SigningRules.For(document);
        return rules.Signers.Count > 0 || document.Catalog.ContainsKey("Perms") ? rules : null;
    }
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
