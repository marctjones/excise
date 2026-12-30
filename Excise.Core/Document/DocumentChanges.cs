using System.Text;
using Excise.Core.Document.Signing;
using Excise.Objects.IO;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// One object that differs from the file: its text as a save would write it and, for a stream, its
/// encoded bytes. Never encrypted, whatever the file is.
/// </summary>
internal sealed record ChangedObject(int Number, int Generation, string Text, byte[]? StreamData)
{
    internal static ChangedObject From(int number, int generation, PdfObject obj)
    {
        if (obj is not PdfStream stream)
            return new ChangedObject(number, generation, PdfObjectWriter.Serialize(obj), null);
        var dictionary = new StringBuilder();
        PdfObjectWriter.SerializeStreamDictionary(stream, dictionary);
        return new ChangedObject(number, generation, dictionary.ToString(), stream.EncodedData);
    }

    internal PdfObject ToObject()
    {
        var obj = DocumentChanges.Parse(Text);
        if (StreamData != null)
        {
            var dictionary = obj as PdfDictionary
                ?? throw new InvalidDataException($"Object {Number} has stream data but no dictionary.");
            obj = new PdfStream(dictionary, StreamData) { ["Length"] = new PdfInteger(StreamData.Length) };
        }
        return new PdfIndirectObject(Number, Generation, obj).Value;
    }
}

/// <summary>
/// The unsaved changes of an open document (#2664): enough to open the same file again with them in
/// place, through <see cref="PdfOpenOptions.Changes"/>. Undo history is not part of it.
/// </summary>
/// <remarks>
/// <see cref="Capture"/> is quick and runs where the document is edited, because it must not see half an
/// edit; it shares the streams' bytes, so <see cref="Write"/> can follow on another thread.
/// </remarks>
internal sealed class DocumentChanges
{
    private static readonly byte[] Signature = "EXCISECH"u8.ToArray();
    private const int FormatVersion = 1;

    private IReadOnlyList<ChangedObject> _objects = [];
    private int[] _removedObjects = [];
    private int[] _removedPages = [];
    private int[] _removedAnnotations = [];
    private bool _stripsCertification;
    private string _info = string.Empty;
    private string _id = string.Empty;

    /// <summary>How many objects differ from the file.</summary>
    internal int ChangedObjectCount => _objects.Count;

    internal static DocumentChanges Capture(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var (changed, removed) = document.CaptureChangedObjects();
        var (pages, annotations) = document.LoadedPages?.RecordedRemovals ?? ([], []);
        return new DocumentChanges
        {
            _objects = changed,
            _removedObjects = removed,
            _removedPages = pages,
            _removedAnnotations = annotations,
            _stripsCertification = document.CertificationRemovals != null,
            _info = TrailerEntry(document, "Info"),
            _id = TrailerEntry(document, "ID"),
        };
    }

    private static string TrailerEntry(PdfDocument document, string key) =>
        document.Trailer.GetOptional(key) is { } value ? PdfObjectWriter.Serialize(value) : string.Empty;

    /// <summary>Put the changed objects over the file's. Called while it opens, before anything reads its catalog.</summary>
    internal void RestoreObjects(PdfDocumentObjectStore store, PdfDictionary trailer)
    {
        store.RestoreChanges(_objects, _removedObjects);
        if (_info.Length > 0)
            trailer["Info"] = Parse(_info);
        if (_id.Length > 0)
            trailer["ID"] = Parse(_id);
    }

    /// <summary>
    /// What the edits left for the save to do, in the order an edit registers it: cut the references to
    /// removed pages and annotations, then remove a certification that no longer holds.
    /// </summary>
    internal void RestoreSaveActions(PdfDocument document)
    {
        if (_removedPages.Length > 0 || _removedAnnotations.Length > 0)
            document.Pages.RestoreRemovals(_removedPages, _removedAnnotations);
        if (_stripsCertification)
            CertificationStripper.StripOnEverySave(document);
    }

    internal void Write(Stream destination)
    {
        using var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true);
        writer.Write(Signature);
        writer.Write(FormatVersion);
        writer.Write(_stripsCertification);
        WriteText(writer, _info);
        WriteText(writer, _id);
        WriteNumbers(writer, _removedObjects);
        WriteNumbers(writer, _removedPages);
        WriteNumbers(writer, _removedAnnotations);
        writer.Write(_objects.Count);
        foreach (var obj in _objects)
        {
            writer.Write(obj.Number);
            writer.Write(obj.Generation);
            WriteText(writer, obj.Text);
            writer.Write(obj.StreamData != null);
            if (obj.StreamData != null)
                WriteBytes(writer, obj.StreamData);
        }
    }

    /// <exception cref="InvalidDataException">The data is damaged, or another version of Excise wrote it.</exception>
    internal static DocumentChanges Read(Stream source)
    {
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        try
        {
            if (!reader.ReadBytes(Signature.Length).AsSpan().SequenceEqual(Signature) || reader.ReadInt32() != FormatVersion)
                throw new InvalidDataException("These are not changes this version of Excise can read.");
            var changes = new DocumentChanges
            {
                _stripsCertification = reader.ReadBoolean(),
                _info = ReadText(reader),
                _id = ReadText(reader),
                _removedObjects = ReadNumbers(reader),
                _removedPages = ReadNumbers(reader),
                _removedAnnotations = ReadNumbers(reader),
            };
            var count = ReadCount(reader);
            var objects = new List<ChangedObject>();
            for (var i = 0; i < count; i++)
            {
                objects.Add(new ChangedObject(
                    reader.ReadInt32(), reader.ReadInt32(), ReadText(reader),
                    reader.ReadBoolean() ? ReadBytes(reader) : null));
            }
            changes._objects = objects;
            return changes;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The saved changes are cut short.", ex);
        }
    }

    internal static PdfObject Parse(string text)
    {
        using var parser = new PdfParser(Encoding.Latin1.GetBytes(text + "\n"));
        return parser.ParseObject();
    }

    // Serialized PDF is bytes held as Latin-1 characters.
    private static void WriteText(BinaryWriter writer, string text) => WriteBytes(writer, Encoding.Latin1.GetBytes(text));

    private static string ReadText(BinaryReader reader) => Encoding.Latin1.GetString(ReadBytes(reader));

    private static void WriteBytes(BinaryWriter writer, byte[] bytes)
    {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] ReadBytes(BinaryReader reader)
    {
        var length = ReadCount(reader);
        var bytes = reader.ReadBytes(length);
        return bytes.Length == length ? bytes : throw new EndOfStreamException();
    }

    private static void WriteNumbers(BinaryWriter writer, int[] numbers)
    {
        writer.Write(numbers.Length);
        foreach (var number in numbers)
            writer.Write(number);
    }

    private static int[] ReadNumbers(BinaryReader reader)
    {
        var count = ReadCount(reader);
        var numbers = new List<int>();
        for (var i = 0; i < count; i++)
            numbers.Add(reader.ReadInt32());
        return numbers.ToArray();
    }

    private static int ReadCount(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        return count >= 0 ? count : throw new InvalidDataException("The saved changes are damaged.");
    }
}
