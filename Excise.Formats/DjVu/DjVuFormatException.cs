namespace Excise.Formats.DjVu;

/// <summary>The file is not a DjVu file, is damaged, or asks for more than <see cref="DjVuLimits"/> allows.</summary>
public sealed class DjVuFormatException(string message) : FormatException(message);
