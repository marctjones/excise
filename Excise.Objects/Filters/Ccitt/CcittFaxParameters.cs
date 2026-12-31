namespace Excise.Objects.Filters.Ccitt;

/// <summary>What fax data needs for decoding (ISO 32000-2 §7.4.6, Table 11).</summary>
/// <param name="K">Below 0 is Group 4, 0 is Group 3 in one dimension, above 0 is Group 3 in two.</param>
/// <param name="Rows">The height, or 0 when it isn't known.</param>
internal readonly record struct CcittFaxParameters(
    int K, int Columns, int Rows, bool BlackIs1 = false, bool EndOfLine = false, bool EncodedByteAlign = false);
