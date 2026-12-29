using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Where a form-field input built for either view reports an edit (#1842). The viewer
/// implements it; the shared input factory calls it, so the single-page layer
/// and the continuous slots cannot store or report a field value differently
/// (#1807).
/// </summary>
internal interface IFormFieldEditSink
{
    /// <summary>The host's pre-store permission check (#1874): false refuses the edit.</summary>
    bool AdmitEdit();

    /// <summary>Why this field may not change, such as a signature that locks it (#2593); null when it may.</summary>
    string? RefusalFor(PdfField field) => null;

    /// <summary>
    /// Offer the edit to a host that stores it itself, in its own time (#2754): null when it does not, for the
    /// input to store. A finished task means there is nothing to store or it was refused. Throws as
    /// <see cref="PdfField.Fill(string?)"/> does for a value the field does not take.
    /// </summary>
    System.Threading.Tasks.Task? StoreInHost(PdfField field, string? value) => null;

    /// <summary>
    /// The value was stored. The sink resolves the page it reports (the field's
    /// own, else the viewer's current page) when this is called, never when the
    /// input was built: a continuous slot's inputs outlive page changes.
    /// </summary>
    void EditStored(PdfField field, string? newValue, string? oldValue);

    /// <summary>The field refused the value (#1671): it was not stored.</summary>
    void EditRejected(string fieldName, string message);
}
