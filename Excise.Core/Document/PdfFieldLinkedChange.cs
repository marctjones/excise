namespace Excise.Core.Document;

/// <summary>
/// A field that changed because another field was set (#2285), and the value it held before.
/// See <see cref="PdfField.LinkedChanges"/>.
/// </summary>
public sealed record PdfFieldLinkedChange(PdfField Field, string? OldValue);
