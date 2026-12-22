namespace Excise.App.Services;

/// <summary>
/// The user's answer when a new file would still hold content under areas marked for redaction
/// (#2561). Cancel is the fail-closed value: a context that cannot ask writes no file.
/// </summary>
internal enum MarkedAreasDecision
{
    /// <summary>Write no file.</summary>
    Cancel = 0,

    /// <summary>Remove the marked content from the new file. The open document keeps its marks.</summary>
    Redact = 1,

    /// <summary>Write the file with the marked content, or there are no marks on its pages.</summary>
    Keep = 2,
}
