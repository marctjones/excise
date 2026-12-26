namespace Excise.Copy.Tests;

/// <summary>What a scorer reads out of HTML, RTF or plain text.</summary>
internal sealed class CopiedDocument
{
    public List<CopiedWord> Words { get; } = [];
    public List<string> Paragraphs { get; } = [];
    public List<CopiedListItem> Lists { get; } = [];
    public List<CopiedCell> Cells { get; } = [];
    public List<CopiedLink> Links { get; } = [];
}

internal sealed record CopiedWord(string Text, bool Bold, bool Italic);

internal sealed record CopiedListItem(int Level, string Marker);

internal sealed record CopiedCell(int Row, int Column, string Text);

internal sealed record CopiedLink(string Text, string Href);
