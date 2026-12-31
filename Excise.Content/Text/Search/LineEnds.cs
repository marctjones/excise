namespace Excise.Content.Text.Search;

/// <summary>What a page's text reads where a line ends.</summary>
internal enum LineEnds
{
    /// <summary>A space where the text goes on in the next line of its block. A hyphen there stays. Nothing at any other change of line.</summary>
    AsDrawn,

    /// <summary>As <see cref="AsDrawn"/>, but a hyphen goes where the text goes on in the next line, so a word that is split there reads whole.</summary>
    WordsJoined,

    /// <summary>A space at every change of line, and no hyphen at the end of one.</summary>
    AllJoined,

    /// <summary>As <see cref="AllJoined"/>, but a hyphen at the end of a line stays.</summary>
    AllJoinedWithHyphens,
}
