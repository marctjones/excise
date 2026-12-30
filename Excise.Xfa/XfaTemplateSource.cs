using System.Text;
using System.Xml.Linq;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

/// <summary>
/// A form's template packet as read, with the piece of XML text it was read from. A fill changes only the
/// datasets, so the next reading of the packets finds that text again, reads the XML around it and keeps the
/// template (#2629): it is most of a form, and reading it again took most of the time of an entry.
/// </summary>
internal sealed class XfaTemplateSource
{
    // Stands in for the template in the text around it. No document can hold the name.
    private static readonly string Placeholder = "t" + Guid.NewGuid().ToString("N");
    private static readonly byte[] PlaceholderElement = Encoding.ASCII.GetBytes($"<{Placeholder} xmlns=\"\"/>");

    private readonly byte[]? _text;
    private volatile Resolved? _resolved;

    public XfaTemplateSource(XElement element) : this(element, null) { }

    private XfaTemplateSource(XElement element, byte[]? text)
    {
        Element = element;
        _text = text;
    }

    /// <summary>The template packet's root. Shared by every reading of the same text: nothing may change it.</summary>
    public XElement Element { get; }

    private sealed record Resolved(XfaTemplate Template, XElement? LocaleSet, XfaReport Notes);

    /// <summary>The template with its prototypes resolved, from the last time when the locales are the same.</summary>
    public XfaTemplate Resolve(XElement? localeSet, XfaBudget budget, XfaReport report)
    {
        var resolved = _resolved;
        if (resolved == null || !XNode.DeepEquals(resolved.LocaleSet, localeSet))
        {
            var notes = new XfaReport();
            resolved = new Resolved(new XfaTemplate(Element, budget, notes, localeSet), localeSet, notes);
            _resolved = resolved;
        }
        report.NoteAll(resolved.Notes);
        return resolved.Template;
    }

    /// <summary>
    /// The source of <paramref name="template"/>, a child of the root of the document <paramref name="xml"/>
    /// holds. Without its text, and so never found again, when the template is not written the usual way
    /// (<c>&lt;template xmlns="..."&gt;</c>, in an encoding that keeps ASCII).
    /// </summary>
    public static XfaTemplateSource Within(byte[] xml, XElement template)
    {
        if (template.Parent is not { Parent: null } || Find(xml, template.ElementsBeforeSelf().Count()) is not { } range)
            return new XfaTemplateSource(template);
        return new XfaTemplateSource(template, xml[range]);
    }

    /// <summary>
    /// When one of <paramref name="streams"/> holds this template's text, as a child of a root like the one it
    /// was read under, the root of the document they make up, without the template.
    /// </summary>
    public bool TryReadAround(List<PdfStream> streams, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XElement? root)
    {
        root = null;
        if (_text == null)
            return false;
        var around = new MemoryStream();
        bool found = false;
        foreach (var stream in streams)
        {
            ReadOnlySpan<byte> data = stream.DecodedData;
            int at = found ? -1 : data.IndexOf(_text);
            if (at >= 0)
            {
                found = true;
                around.Write(data[..at]);
                around.Write(PlaceholderElement);
                data = data[(at + _text.Length)..];
            }
            around.Write(data);
        }

        // The placeholder is a child of the root only where an element can stand: not in a comment, say.
        if (!found
            || !XfaXmlCarrier.TryLoadXml(around.ToArray(), out var document, out _)
            || document.Root?.Element(Placeholder) is not { } placeholder
            || Element.Parent is not { } was
            || !SameContext(was, document.Root))
        {
            return false;
        }
        placeholder.Remove();
        root = document.Root;
        return true;
    }

    /// <summary>The same encoding, and a root that gives its children the same namespaces and attributes.</summary>
    private static bool SameContext(XElement a, XElement b)
        => a.Document?.Declaration?.Encoding == b.Document?.Declaration?.Encoding
            && a.Name == b.Name
            && a.Attributes().Select(x => (x.Name, x.Value)).SequenceEqual(b.Attributes().Select(x => (x.Name, x.Value)));

    /// <summary>
    /// Where the root's child number <paramref name="index"/> stands in well-formed <paramref name="xml"/>;
    /// null unless it is written <c>&lt;template ...&gt;...&lt;/template&gt;</c> with no other such element in it.
    /// </summary>
    private static Range? Find(ReadOnlySpan<byte> xml, int index)
    {
        int depth = 0, children = 0, start = -1;
        for (int at = 0; ;)
        {
            int step = xml[at..].IndexOf((byte)'<');
            if (step < 0)
                return null;
            at += step;
            var markup = xml[at..];

            int literal = XfaXmlCarrier.LiteralSectionLength(markup);
            if (literal > 1)
            {
                at += literal;
                continue;
            }

            if (start >= 0)
            {
                if (markup.StartsWith("</template"u8))
                    return start..(at + TagLength(markup));
                if (markup.StartsWith("<template"u8))
                    return null;
                at++;
                continue;
            }

            int length = TagLength(markup);
            if (length == 0)
                return null;
            if (markup[1] == '/')
            {
                depth--;
            }
            else
            {
                bool empty = markup[length - 2] == '/';
                if (depth == 1 && children++ == index)
                {
                    if (empty || !markup.StartsWith("<template"u8) || !char.IsWhiteSpace((char)markup["<template".Length]))
                        return null;
                    start = at;
                }
                if (!empty)
                    depth++;
            }
            at += length;
        }
    }

    /// <summary>The length of the tag at the start, whose attribute values may hold a <c>&gt;</c>; 0 when it does not end.</summary>
    private static int TagLength(ReadOnlySpan<byte> markup)
    {
        for (int at = 1; at < markup.Length; at++)
        {
            int step = markup[at..].IndexOfAny((byte)'>', (byte)'"', (byte)'\'');
            if (step < 0)
                return 0;
            at += step;
            if (markup[at] == '>')
                return at + 1;
            int close = markup[(at + 1)..].IndexOf(markup[at]);
            if (close < 0)
                return 0;
            at += close + 1;
        }
        return 0;
    }
}
