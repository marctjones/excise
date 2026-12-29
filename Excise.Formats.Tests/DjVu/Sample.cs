using System.IO.Compression;
using System.Text;
using Excise.Formats.DjVu;

namespace Excise.Formats.Tests.DjVu;

/// <summary>The files in Samples, which make-samples.py makes.</summary>
internal static class Sample
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Samples", name);

    public static byte[] Read(string name) => File.ReadAllBytes(PathOf(name));

    public static DjVuDocument Open(string name) => DjVuDocument.Open(Read(name));

    /// <summary>The pixels of a drawing by DjVuLibre: packed bits of a .pbm, or red, green and blue of a .ppm.</summary>
    public static byte[] Expected(string name)
    {
        using var file = new GZipStream(File.OpenRead(PathOf(name + ".gz")), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        var data = bytes.ToArray();
        var lines = name.EndsWith(".pbm", StringComparison.Ordinal) ? 2 : 3;
        var at = 0;
        for (; lines > 0; at++)
        {
            if (data[at] == '\n')
                lines--;
        }
        return data[at..];
    }

    /// <summary>A DjVu file of one form with the given chunks.</summary>
    public static byte[] Build(string type, params (string Id, byte[] Data)[] chunks)
    {
        using var body = new MemoryStream();
        body.Write(Encoding.ASCII.GetBytes(type));
        foreach (var (id, data) in chunks)
            body.Write(Chunk(id, data));
        return [.. "AT&T"u8, .. Chunk("FORM", body.ToArray())];
    }

    public static byte[] Info(int width, int height, byte flags = 1) =>
        [(byte)(width >> 8), (byte)width, (byte)(height >> 8), (byte)height, 24, 0, 150, 0, 22, flags];

    private static byte[] Chunk(string id, byte[] data)
    {
        byte[] chunk =
        [
            .. Encoding.ASCII.GetBytes(id), (byte)(data.Length >> 24), (byte)(data.Length >> 16),
            (byte)(data.Length >> 8), (byte)data.Length, .. data,
        ];
        return data.Length % 2 == 0 ? chunk : [.. chunk, 0];
    }
}
