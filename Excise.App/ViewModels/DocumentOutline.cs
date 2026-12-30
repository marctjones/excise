using System;
using System.Collections.ObjectModel;
using Excise.App.Models;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The open document's outline (its bookmarks in the file), as the tree the sidebar shows.</summary>
internal sealed class DocumentOutline : ViewModelBase
{
    private readonly ILogger _logger;

    public DocumentOutline(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>The top-level entries; each holds its own children.</summary>
    public ObservableCollection<OutlineNode> Nodes { get; } = [];

    /// <summary>True when the document has at least one outline entry.</summary>
    public bool HasNodes => Nodes.Count > 0;

    public void Load(PdfDocument document)
    {
        try
        {
            var outline = PdfOutlineParser.Parse(document);
            Nodes.Clear();
            foreach (var item in outline)
                Nodes.Add(OutlineNode.From(item));
            RaiseHasNodes();
            _logger.LogInformation(">>> STEP 8b: Outline parsed — {Count} top-level entries", outline.Count);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Failed to parse document outline");
            Clear();
        }
    }

    public void Clear()
    {
        Nodes.Clear();
        RaiseHasNodes();
    }

    /// <summary>For a failed open, which empties <see cref="Nodes"/> before the rest of the document's state fits.</summary>
    public void RaiseHasNodes() => this.RaisePropertyChanged(nameof(HasNodes));
}
