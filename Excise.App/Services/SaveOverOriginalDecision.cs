namespace Excise.App.Services;

/// <summary>
/// The answer to "replace the file you opened?", asked by the first Save of an edited original
/// (#2599). <see cref="Cancel"/> is the fail-closed value: a context that cannot ask writes nothing.
/// </summary>
internal enum SaveOverOriginalDecision
{
    /// <summary>Write nothing; the edits stay unsaved.</summary>
    Cancel = 0,

    /// <summary>Write over the opened file, now and for later saves of it.</summary>
    Replace = 1,

    /// <summary>Go to Save As instead, and leave the opened file alone.</summary>
    SaveCopy = 2,
}
