using System;
using System.Collections.Generic;

namespace Excise.App.ViewModels;

/// <summary>What an edit changed in the open document.</summary>
[Flags]
internal enum DocumentChangeKinds
{
    None = 0,

    /// <summary>What the pages draw, form fields and comments aside.</summary>
    PageContent = 1,

    /// <summary>Annotations of any kind: comments, stamps, signature pictures, redaction marks.</summary>
    Comments = 2,

    /// <summary>The value of a form field, or which fields there are.</summary>
    FieldValues = 4,

    /// <summary>Which pages there are, their order, or their size and rotation.</summary>
    PageOrder = 8,

    /// <summary>The document on screen is the file a save just wrote, read again.</summary>
    Saved = 16,

    /// <summary>An edit of which nothing narrower is known.</summary>
    Everything = PageContent | Comments | FieldValues | PageOrder,
}

/// <summary>One edit, as <see cref="OpenDocument.ReportChange"/> passes it on.</summary>
/// <param name="Kinds">What changed.</param>
/// <param name="Pages">The numbers (from 1) of the pages it changed; null when that is not known.</param>
internal sealed record DocumentChange(DocumentChangeKinds Kinds, IReadOnlyCollection<int>? Pages)
{
    /// <summary>The pages stayed where they were and only <see cref="Pages"/> differ, so the rest can be kept.</summary>
    public bool KeepsOtherPages => Pages != null && (Kinds & (DocumentChangeKinds.PageOrder | DocumentChangeKinds.Saved)) == 0;
}
