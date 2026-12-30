using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;

namespace Excise.Xfa;

/// <summary>
/// One change to a dynamic XFA form worked out beside the document (#2754), so that its scripts, calculations
/// and layout can take their time while the window stays in use. Three steps: a constructor method copies the
/// form's data, on the thread that owns the document; <see cref="Run"/> does the work on the copy, and writes the
/// pages there too (#2925), on any thread; <see cref="Apply"/> puts the finished data and pages in the document, on the owning thread again.
/// Until then the document is as it was, so nothing half done can be saved, and work that is dropped needs no undo.
/// </summary>
/// <remarks>The change is made by the code that makes it on a document: only what it works on differs.</remarks>
internal sealed class XfaFormWork
{
    private readonly PdfDocument _document;
    private readonly XfaFillSession _session;
    private readonly XfaDataSnapshot _start;
    private readonly PdfDocument _copy = PdfDocument.CreateNew();
    private readonly XfaFormCopy _facts;
    private readonly PdfDictionary _copyForm = new();
    private readonly List<(PdfStream Own, PdfStream Copy)> _streams = new();
    private readonly PdfObject? _copyXfa;
    private readonly Action<PdfDocument, XfaFillSession, CancellationToken> _change;
    private XfaFillSession? _worked;

    /// <summary>The copy has the document's pages, without what is on them.</summary>
    private readonly bool _hasPages;

    /// <summary>The first number of the objects that writing the pages added to the copy; null when it didn't.</summary>
    private int? _firstWritten;

    private XfaFormWork(PdfDocument document, Action<PdfDocument, XfaFillSession, CancellationToken> change, XfaDataSnapshot? from = null)
    {
        _document = document;
        _change = change;
        _session = document.XfaFillSession
            ?? throw new InvalidOperationException(document.XfaFillRefusal ?? "the document is not a dynamic XFA form excise laid out");
        _start = XfaDynamicFill.CaptureData(document);
        _facts = new XfaFormCopy
        {
            PageCount = document.PageCount,
            Fonts = XfaFormFonts.Read(document),
            PagesProblem = PdfXfaLayout.PagesProblem(document),
            AnnotatedPage = PdfXfaLayout.AnnotatedPage(document),
        };

        from?.PutBack(document);
        try
        {
            Presence = _session.Presence;
            Libraries = _session.Libraries.Copy();
            _copyXfa = CopyPackets();
        }
        finally
        {
            if (from != null)
                _start.PutBack(document);
        }
        if (_copyXfa != null)
            _copyForm["XFA"] = _copyXfa;
        _copy.Catalog["AcroForm"] = _copyForm;
        _hasPages = PdfXfaLayout.StandIn(document, _copy);
    }

    private IReadOnlyDictionary<string, string> Presence { get; }

    private XfaLibraries Libraries { get; }

    /// <summary>Give the field named <paramref name="fieldName"/> a value, as <see cref="PdfFieldFilling.SetValue"/> does.</summary>
    public static XfaFormWork Fill(PdfDocument document, string fieldName, string? value, bool held = false) =>
        new(document, (copy, session, cancellation) =>
        {
            var info = session.Find(fieldName)
                ?? throw new InvalidOperationException($"Field '{fieldName}' of the XFA form was not filled: it is no longer in the form.");
            XfaDynamicFill.Fill(copy, session, info, value, fieldName, held, cancellation);
        });

    /// <summary>Press the button named <paramref name="fieldName"/>: run its script (#2878).</summary>
    public static XfaFormWork Press(PdfDocument document, string fieldName) =>
        new(document, (copy, session, cancellation) =>
        {
            var button = session.Find(fieldName)
                ?? throw new InvalidOperationException($"The button '{fieldName}' is no longer in the form.");
            XfaDynamicFill.Press(copy, session, button, cancellation);
        });

    /// <summary>Add a row to the section, or remove a row, that <paramref name="expression"/> names.</summary>
    public static XfaFormWork ChangeRow(PdfDocument document, string expression, bool add) =>
        new(document, (copy, _, cancellation) => XfaDynamicFill.ChangeInstances(copy, [expression], add, cancellation));

    /// <summary>Put the form's data back as <paramref name="snapshot"/> holds it, for Undo and Redo.</summary>
    public static XfaFormWork Restore(PdfDocument document, XfaDataSnapshot snapshot) =>
        new(document, static (copy, session, cancellation) =>
        {
            foreach (var note in PdfXfaLayout.Relayout(copy, session, cancellation))
                session.Note(note);
        }, snapshot);

    /// <summary>What the person answered to the questions of the form's scripts so far; null when nobody can be asked.</summary>
    public IReadOnlyList<(XfaQuestion Question, int Answer)>? Answers { get; set; }

    /// <summary>The question that ended <see cref="Run"/>. There is nothing to apply: ask it, and start again with the answer.</summary>
    public XfaQuestion? Question { get; private set; }

    /// <summary>Why the scripts were ended before they were done; null when they ran.</summary>
    public string? ScriptsEnded => _worked?.Scripts.Ended;

    /// <summary>
    /// Do the work on the copy. Throws what the change throws on a document, <see cref="ArgumentException"/> for a
    /// value the field does not take included. Once for each object.
    /// </summary>
    /// <param name="stopScripts">Ends the scripts alone: their changes are dropped, and the person's own is laid out.</param>
    /// <param name="cancellation">Ends all of it with an <see cref="OperationCanceledException"/>.</param>
    public void Run(CancellationToken stopScripts, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopScripts, cancellation);
        var worked = _session.ForCopy(_facts, new XfaScriptClock(stop.Token) { Questions = Answers is { } answers ? new XfaQuestions(answers) : null });
        worked.Presence = Presence;
        worked.Libraries = Libraries;
        _copy.XfaFillSession = worked;
        try
        {
            _change(_copy, worked, cancellation);
        }
        catch (XfaQuestionException ex)
        {
            Question = ex.Question;
            return;
        }
        cancellation.ThrowIfCancellationRequested();
        if (_hasPages && !worked.Unchanged && _facts is { Computed: { } computed, Report: { } report })
            WriteBeside(worked, computed, report, cancellation);
        _worked = worked;
    }

    private void WriteBeside(XfaFillSession worked, PdfXfaLayout.Computed computed, XfaReport report, CancellationToken cancellation)
    {
        int first = _copy.NextFreeObjectNumber;
        try
        {
            PdfXfaLayout.WritePages(_copy, worked, computed, report, new XfaBudget(_session.Options.TimeLimit, cancellation));
            _firstWritten = first;
        }
        catch (InvalidOperationException)
        {
            // Apply writes them on the document, and says why when it can't.
        }
    }

    /// <summary>
    /// Put the result in the document. Null when the form's data changed since the copy was made: nothing was done,
    /// and the change can be worked out again. Throws <see cref="InvalidOperationException"/> when the pages can't take it;
    /// the document is then unchanged. After a button that changed nothing <see cref="XfaFillSession.LastChange"/> is null.
    /// </summary>
    public XfaFillChange? Apply()
    {
        if (_worked is not { } worked || (_facts.Computed == null && !worked.Unchanged))
            throw new InvalidOperationException("the form was not worked out.");
        if (!ReferenceEquals(_document.XfaFillSession, _session) || !_start.IsCurrent(_document))
            return null;
        if (worked.Unchanged)
        {
            _session.Adopt(worked);
            _session.LastChange = null;
            return new XfaFillChange(_start, _start);
        }
        if (PdfXfaLayout.PagesProblem(_document) is { } problem)
            throw new InvalidOperationException($"the form cannot be laid out again: {problem}");

        if (_firstWritten is { } first && PdfXfaLayout.TakePages(_document, _copy, first))
        {
            PutPackets();
            foreach (var note in _facts.Report!.Notes)
                _session.Note(note);
            _session.Update(worked.Form, worked.Fields);
            return Done(worked);
        }

        PutPackets();
        var shown = _session.Presence;
        _session.Presence = worked.Presence;
        IReadOnlyList<string> notes;
        try
        {
            notes = PdfXfaLayout.WritePages(_document, _session, _facts.Computed!, _facts.Report!, new XfaBudget(_session.Options.TimeLimit, CancellationToken.None));
        }
        catch
        {
            _session.Presence = shown;
            _start.PutBack(_document);
            throw;
        }
        foreach (var note in notes)
            _session.Note(note);
        return Done(worked);
    }

    private XfaFillChange Done(XfaFillSession worked)
    {
        _session.Adopt(worked);
        var change = new XfaFillChange(_start, XfaDynamicFill.CaptureData(_document));
        _session.LastChange = worked.LastChange == null ? null : change;
        return change;
    }

    private PdfObject? CopyPackets()
    {
        if (!XfaXmlCarrier.TryGetXfa(_document, out _, out var entry))
            return null;
        var copy = _document.Resolve(entry) switch
        {
            PdfStream single => Copy(single),
            PdfArray array => new PdfArray(array.Select(item => _document.Resolve(item) is PdfStream stream ? Copy(stream) : _document.Resolve(item))),
            _ => (PdfObject?)null,
        };
        // The template is read once for a document, and the copy is the same form.
        if (copy != null && XfaPackets.TryRead(_document, out var packets, out _)
            && XfaPackets.ReadPacketStreams(_document) is { } read && read.All(s => _streams.Exists(p => ReferenceEquals(p.Own, s))))
        {
            _copy.XfaPacketsMemo = new XfaPacketsMemo(read.ConvertAll(s => _streams.Find(p => ReferenceEquals(p.Own, s)).Copy), packets!.WithOwnData());
        }
        return copy;

        PdfStream Copy(PdfStream own)
        {
            var stream = new PdfStream(own.DecodedData);
            _streams.Add((own, stream));
            return stream;
        }
    }

    /// <summary>Give the document the copy's packets: new bytes for its own streams, and a stream or an order the change made.</summary>
    private void PutPackets()
    {
        if (!XfaXmlCarrier.TryGetXfa(_document, out var form, out var entry))
            return;
        foreach (var (own, copy) in _streams)
        {
            if (!ReferenceEquals(own.DecodedData, copy.DecodedData))
                own.DecodedData = copy.DecodedData;
        }

        var now = _copy.Resolve(_copyForm.GetOptional("XFA") ?? PdfNull.Instance);
        if (!ReferenceEquals(now, _copyXfa) && now is PdfStream whole)
        {
            form["XFA"] = _document.AddIndirectObject(PdfStream.CreateCompressed(whole.DecodedData));
        }
        else if (now is PdfArray array && _document.Resolve(entry) is PdfArray own && array.Count != own.Count)
        {
            // A datasets packet, with its name before it, is all a change ever inserts.
            for (int i = 0; i + 1 < array.Count; i += 2)
            {
                if (_copy.Resolve(array[i + 1]) is PdfStream added && !_streams.Exists(p => ReferenceEquals(p.Copy, added)))
                {
                    own.Insert(i, _document.AddIndirectObject(PdfStream.CreateCompressed(added.DecodedData)));
                    own.Insert(i, array[i]);
                }
            }
        }
    }
}

/// <summary>What a layout on a copy of a form (<see cref="XfaFormWork"/>) needs to know of the document, and what it found.</summary>
internal sealed class XfaFormCopy
{
    public required int PageCount { get; init; }

    public required XfaFormFonts Fonts { get; init; }

    /// <inheritdoc cref="PdfXfaLayout.PagesProblem"/>
    public string? PagesProblem { get; init; }

    /// <inheritdoc cref="PdfXfaLayout.AnnotatedPage"/>
    public int? AnnotatedPage { get; init; }

    public PdfXfaLayout.Computed? Computed { get; set; }

    public XfaReport? Report { get; set; }
}

/// <summary>A limit or the person ended the form's scripts; the message says which.</summary>
internal sealed class XfaScriptsEndedException(string reason) : InvalidOperationException(reason);
