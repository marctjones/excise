using System;

namespace Excise.Content.Text.Search;

/// <summary>How a letter follows on the letters before it (<see cref="PageLines.StepsOf"/>).</summary>
[Flags]
internal enum LetterStep : byte
{
    /// <summary>Right after the letter before it, on its line.</summary>
    None = 0,

    /// <summary>The letter draws nothing, such as a space.</summary>
    Blank = 1,

    /// <summary>It is not on the line of the letter before it, so a word ends between them (#1834).</summary>
    OtherLine = 2,

    /// <summary>It is too far from the last glyph to be read as going on from it (#942).</summary>
    Apart = 4,

    /// <summary>It starts the next line of its block, which the page does not draw right after this one (#1883).</summary>
    OffStreamWrap = 8,

    /// <summary>A match that runs over it needs another box from here (#1791).</summary>
    NewLine = 16,

    /// <summary>A word can't go on into it from the letter before it (<see cref="Excise.Content.Text.WordSpaces.WordStarts"/>).</summary>
    WordStart = 32,

    /// <summary>It starts the line that the line of the glyph before it wraps onto (<see cref="PageLines.IsWrap"/>).</summary>
    Wrap = 64,
}
