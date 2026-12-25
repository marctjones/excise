using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Excise.App.Models;

internal enum UserGuideBlockKind { Heading, Paragraph, Bullet, Step }

/// <summary>One heading, paragraph or list item. <see cref="Number"/> is a step's place in its list.</summary>
internal sealed record UserGuideBlock(UserGuideBlockKind Kind, string Text, int Number = 0)
{
    /// <summary>The text cut at its ** marks; every second part is bold.</summary>
    public IEnumerable<(string Text, bool Bold)> Runs() =>
        Text.Split("**").Select((part, i) => (part, i % 2 == 1)).Where(run => run.part.Length > 0);
}

/// <summary>One task, such as "Fill in a form".</summary>
internal sealed record UserGuideTopic(string Title, IReadOnlyList<UserGuideBlock> Blocks)
{
    /// <summary>Whether every word of <paramref name="query"/> is somewhere in the topic.</summary>
    public bool Matches(string? query) =>
        (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            Title.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
            Blocks.Any(block => block.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)));

    /// <summary>What a screen reader and the topic list call it.</summary>
    public override string ToString() => Title;
}

/// <summary>
/// The user guide behind Help ▸ Excise Help (#2467): Assets/help/guide.md, built into the app so there is
/// nothing to download or lose. Its first lines say how it is written.
/// </summary>
internal sealed record UserGuide(IReadOnlyList<UserGuideTopic> Topics)
{
    internal const string ResourceName = "help/guide.md";

    /// <param name="shortcut">The keys of a command on this computer, by command id.</param>
    /// <param name="resource">Which guide: the phone has one of its own.</param>
    public static UserGuide Load(Func<string, string> shortcut, string resource = ResourceName)
    {
        using var stream = typeof(UserGuide).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"{resource} is not built into the app.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), shortcut);
    }

    internal static UserGuide Parse(string markdown, Func<string, string> shortcut)
    {
        markdown = Regex.Replace(markdown.ReplaceLineEndings("\n"), "<!--.*?-->", "", RegexOptions.Singleline);
        markdown = Regex.Replace(markdown, @"\{key:([\w.]+)\}", match => shortcut(match.Groups[1].Value));

        var topics = new List<UserGuideTopic>();
        List<UserGuideBlock>? blocks = null;
        foreach (var line in markdown.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                blocks = [];
                topics.Add(new UserGuideTopic(line[2..], blocks));
                continue;
            }
            if (blocks == null)
                throw new FormatException($"The guide has text before its first topic: {line}");

            var step = Regex.Match(line, @"^(\d+)\. (.+)$");
            blocks.Add(
                line.StartsWith("## ", StringComparison.Ordinal) ? new(UserGuideBlockKind.Heading, line[3..])
                : line.StartsWith("- ", StringComparison.Ordinal) ? new(UserGuideBlockKind.Bullet, line[2..])
                : step.Success ? new(UserGuideBlockKind.Step, step.Groups[2].Value,
                    int.Parse(step.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                : new(UserGuideBlockKind.Paragraph, line));
        }
        return new UserGuide(topics);
    }
}
