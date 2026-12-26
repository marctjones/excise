using System.Text;

namespace Excise.Repository.Tests;

/// <summary>
/// Feature areas the suite can recognise from names already in the tree.
/// A name counts only when one of its PascalCase or dotted words is a recorded token.
/// </summary>
internal static class FeatureAreas
{
    private static readonly Dictionary<string, string> Tokens = new(StringComparer.Ordinal)
    {
        ["CertificateSignatures"] = "Signatures",
        ["Certificate"] = "Signatures",
        ["Signatures"] = "Signatures",
        ["Signature"] = "Signatures",
        ["UnsavedChanges"] = "Recovery",
        ["Recovery"] = "Recovery",
        ["Printing"] = "Print",
        ["Print"] = "Print",
        ["DocumentOpen"] = "Session",
        ["OpenedImage"] = "Session",
        ["Session"] = "Session",
        ["RedactionReview"] = "Redaction",
        ["RedactionMarks"] = "Redaction",
        ["Redaction"] = "Redaction",
        ["HiddenContent"] = "HiddenContent",
        ["HiddenText"] = "HiddenContent",
        ["FormScriptsNotice"] = "Forms",
        ["FormScripts"] = "Forms",
        ["Forms"] = "Forms",
        ["Form"] = "Forms",
        ["Xfa"] = "Forms",
        ["AnnotationSelection"] = "Annotations",
        ["Annotations"] = "Annotations",
        ["Annotation"] = "Annotations",
        ["StickyNote"] = "Annotations",
        ["StickyNoteCard"] = "Annotations",
        ["Comments"] = "Annotations",
        ["Comment"] = "Annotations",
        ["Permissions"] = "Security",
        ["Permission"] = "Security",
        ["Encryption"] = "Security",
        ["Security"] = "Security",
        ["Search"] = "Search",
        ["SelectAll"] = "Search",
        ["Selection"] = "Search",
        ["Scripting"] = "Scripting",
        ["Script"] = "Scripting",
        ["Thumbnails"] = "Thumbnails",
        ["Thumbnail"] = "Thumbnails",
        ["Bookmarks"] = "Bookmarks",
        ["Bookmark"] = "Bookmarks",
        ["Attachments"] = "Attachments",
        ["Attachment"] = "Attachments",
        ["Bates"] = "Bates",
        ["PageOrganization"] = "PageOrganization",
        ["OutgoingCopies"] = "Share",
        ["Share"] = "Share",
        ["Typewriter"] = "Typewriter",
        ["TypewriterStyle"] = "Typewriter",
        ["Navigation"] = "Navigation",
        ["Sidebar"] = "Navigation",
        ["History"] = "History",
        ["Placement"] = "Placement",
        ["Accessibility"] = "Accessibility",
        ["Accessible"] = "Accessibility",
        ["AccessibleContent"] = "Accessibility",
        ["Pipeline"] = "Viewing",
        ["Continuous"] = "Viewing",
        ["ContinuousGrid"] = "Viewing",
        ["SinglePage"] = "Viewing",
    };

    public static string? AreaOf(string name)
    {
        if (Tokens.TryGetValue(name, out var whole)) return whole;
        foreach (var word in Words(name))
        {
            if (Tokens.TryGetValue(word, out var area)) return area;
        }

        return null;
    }

    public static SortedSet<string> AreasIn(IEnumerable<string> names)
    {
        var areas = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var area = AreaOf(name);
            if (area is not null) areas.Add(area);
        }

        return areas;
    }

    internal static IEnumerable<string> Words(string name)
    {
        foreach (var part in name.Split(['.', '/', '\\', '_', '-', '+'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Tokens.ContainsKey(part))
            {
                yield return part;
                continue;
            }

            var current = new StringBuilder();
            foreach (var c in part)
            {
                if (char.IsUpper(c) && current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                current.Append(c);
            }

            if (current.Length > 0) yield return current.ToString();
        }
    }
}
