using System;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Told when background work starts and ends on a document (#2384): a page render, a
/// thumbnail, an index build. A host that reclaims a released document's memory waits until
/// the work still running on that document has ended, because until then the work keeps it
/// reachable.
/// </summary>
public interface IDocumentWorkTracker
{
    /// <summary>Work on <paramref name="document"/> starts; disposing the result ends it. Any thread.</summary>
    IDisposable BeginWork(PdfDocument document);
}
