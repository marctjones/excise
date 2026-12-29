using System.Collections.Generic;
using Excise.Core.Document;

namespace Excise.App.Models;

/// <summary>
/// One repeating section of a dynamic XFA form, as the Form rows panel shows it (#2032): its rows and
/// whether a row can be added (below <c>occur max</c>) or removed (above <c>occur min</c>).
/// </summary>
/// <param name="Title">The section's name, made safe to display.</param>
/// <param name="Summary">Its row count and limits, or why its rows cannot change.</param>
/// <param name="Expression">The SOM expression <c>XfaDynamicFill.AddInstance</c> takes.</param>
/// <param name="CanAdd">A row can be added; false at occur max or when the section is not managed.</param>
/// <param name="Rows">Its rows, in order.</param>
internal sealed record XfaRowSection(string Title, string Summary, string Expression, bool CanAdd, IReadOnlyList<XfaRow> Rows)
{
    /// <summary>The Add row button's tooltip: what it does, or why it is disabled.</summary>
    public string AddToolTip { get; init; } = string.Empty;

    /// <summary>The section's accessible name for the Add row button.</summary>
    public string AddAutomationName => UiText.Format(Strings.AddARowTo, Title);
}

/// <summary>One row (instance) of an <see cref="XfaRowSection"/>.</summary>
/// <param name="Label">"Row n", with its page when it shows a field.</param>
/// <param name="SomPath">The SOM path <c>XfaDynamicFill.RemoveInstance</c> takes.</param>
/// <param name="CanRemove">The row can be removed; false at occur min or when the section is not managed.</param>
/// <param name="RemoveToolTip">What Remove does, or why it is disabled.</param>
/// <param name="SectionTitle">The section's title, for the accessible name.</param>
/// <param name="Area">Where the row's fields are; null when it shows none.</param>
internal sealed record XfaRow(
    string Label, string SomPath, bool CanRemove, string RemoveToolTip, string SectionTitle, PdfPageRect? Area)
{
    /// <summary>The row is on a page, so its label goes there (#2553).</summary>
    public bool CanShow => Area != null;

    /// <summary>What a click on the label does, or why it does nothing.</summary>
    public string ShowToolTip => CanShow ? Strings.GoToThisRow : Strings.ThisRowShowsNoFieldOn;

    /// <summary>The accessible name of the label's button.</summary>
    public string ShowAutomationName => UiText.Format(Strings.GoToOf, Label, SectionTitle);

    /// <summary>The accessible name of the Remove button.</summary>
    public string RemoveAutomationName => UiText.Format(Strings.RemoveOf, Label, SectionTitle);
}
