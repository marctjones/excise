using Excise.Core.Document;
using Excise.Forms;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Where a form-field input reports an edit (#1842). The viewer
/// implements it; the input factory calls it.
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
    /// <see cref="PdfFieldFilling.Fill"/> does for a value the field does not take. A push button is pressed with
    /// no value (#2878).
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
