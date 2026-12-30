using System.Globalization;
using System.Text;

namespace Excise.Core.Parsing;

/// <summary>
/// Tokenizer for PDF syntax.
/// Reads a stream and produces tokens according to ISO 32000-2:2020 Section 7.2.
/// </summary>
internal class PdfLexer : IDisposable
{
    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly byte[] _buffer;
    private int _bufferPos;
    private int _bufferLen;
    private const int BufferSize = 8192;
    private const int DefaultMaxRecoveredStreamBytes = 128 * 1024 * 1024;

    // PDF whitespace characters (ISO 32000-2:2020 Table 1)
    private static readonly HashSet<byte> Whitespace = new() { 0, 9, 10, 12, 13, 32 };

    // PDF delimiter characters (ISO 32000-2:2020 Table 2)
    private static readonly HashSet<byte> Delimiters = new()
    {
        (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']',
        (byte)'{', (byte)'}', (byte)'/', (byte)'%'
    };

    /// <summary>
    /// Creates a new lexer for the specified stream.
    /// </summary>
    public PdfLexer(Stream stream, bool ownsStream = false)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _ownsStream = ownsStream;
        _buffer = new byte[BufferSize];
        _bufferPos = 0;
        _bufferLen = 0;
    }

    /// <summary>
    /// Creates a new lexer for the specified byte array.
    /// </summary>
    public PdfLexer(byte[] data) : this(new MemoryStream(data, writable: false), ownsStream: true)
    {
    }

    /// <summary>
    /// Current position in the stream.
    /// </summary>
    public long Position => _stream.Position - _bufferLen + _bufferPos;

    /// <summary>
    /// Seek to a specific position in the stream.
    /// </summary>
    public void Seek(long position)
    {
        // A malformed xref table or hostile offset can yield a negative or
        // past-EOF position. Reject it with a typed PdfParseException instead
        // of letting MemoryStream throw a raw ArgumentOutOfRangeException. (#352)
        if (position < 0 || position > _stream.Length)
            throw new PdfParseException($"Invalid seek offset {position} (stream length {_stream.Length})");
        _stream.Position = position;
        _bufferPos = 0;
        _bufferLen = 0;
    }

    /// <summary>
    /// Read the next token from the stream.
    /// </summary>
    public PdfToken NextToken()
    {
        SkipWhitespaceAndComments();

        long startPos = Position;
        int c = ReadByte();

        if (c == -1)
            return new PdfToken(PdfTokenType.Eof, string.Empty, startPos);

        // Array delimiters
        if (c == '[')
            return new PdfToken(PdfTokenType.ArrayStart, "[", startPos);
        if (c == ']')
            return new PdfToken(PdfTokenType.ArrayEnd, "]", startPos);

        // Dictionary or hex string
        if (c == '<')
        {
            int next = PeekByte();
            if (next == '<')
            {
                ReadByte(); // consume second <
                return new PdfToken(PdfTokenType.DictionaryStart, "<<", startPos);
            }
            return ReadHexString(startPos);
        }

        if (c == '>')
        {
            int next = PeekByte();
            if (next == '>')
            {
                ReadByte(); // consume second >
                return new PdfToken(PdfTokenType.DictionaryEnd, ">>", startPos);
            }
            throw new PdfParseException($"Unexpected '>' at position {startPos}");
        }

        // Literal string
        if (c == '(')
            return ReadLiteralString(startPos);

        // Name
        if (c == '/')
            return ReadName(startPos);

        // Comment
        if (c == '%')
            return ReadComment(startPos);

        // Number or keyword
        if (IsNumberStart(c))
        {
            UnreadByte();
            return ReadNumberOrKeyword(startPos);
        }

        // Keyword (true, false, null, obj, endobj, etc.)
        // Keywords always start with an ASCII letter (or '*' for hex-string-like)
        if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
        {
            UnreadByte();
            return ReadKeyword(startPos);
        }

        throw new PdfParseException($"Unexpected character '{(char)c}' (0x{c:X2}) at position {startPos}");
    }

    /// <summary>Go past the first byte of the token after <paramref name="position"/>, which could not be read.</summary>
    internal void SkipByteOfTokenAt(long position)
    {
        Seek(position);
        SkipWhitespaceAndComments();
        ReadByte();
    }

    /// <summary>
    /// Peek at the next token without consuming it.
    /// </summary>
    public PdfToken PeekToken()
    {
        long savedPos = Position;
        var token = NextToken();
        Seek(savedPos);
        return token;
    }

    /// <summary>
    /// Read stream data after the 'stream' keyword.
    /// </summary>
    /// <param name="length">Number of bytes to read.</param>
    public byte[] ReadStreamData(int length)
    {
        if (length < 0)
            throw new PdfParseException($"Invalid negative stream length: {length}");

        SkipStreamDataLineEnding();

        // Size the buffer by the bytes that ACTUALLY REMAIN, never by the
        // declared /Length (#884). /Length is attacker- and
        // producer-controlled: pdfium/bug_452455.pdf is 1,082 bytes and declares
        // /Length 536870911, which allocated 512 MB before reading a single
        // byte. The truncation path below already returned the short data, so
        // the allocation bought nothing but a memory-exhaustion lever on a file
        // small enough to arrive over any channel.
        //
        // Position accounts for the unread portion of the lexer buffer
        // (_stream.Position - _bufferLen + _bufferPos), so `available` is the
        // real distance to EOF from the first stream byte, not from wherever the
        // underlying stream's cursor happens to sit. Getting that wrong by the
        // buffered amount would silently return SHORT data on a healthy stream —
        // a redaction leak, not a perf bug — which is why
        // ReadStreamData_LargeStreamAfterBufferedTokens_ReturnsExactBytes pins
        // it.
        long available = Math.Max(0, _stream.Length - Position);
        int toRead = available < length ? (int)available : length;

        var data = new byte[toRead];
        int totalRead = 0;

        // First, consume buffered data
        if (_bufferLen > _bufferPos)
        {
            int bufferedAvailable = _bufferLen - _bufferPos;
            int toCopy = Math.Min(bufferedAvailable, toRead);
            Array.Copy(_buffer, _bufferPos, data, 0, toCopy);
            _bufferPos += toCopy;
            totalRead = toCopy;
        }

        // Read remaining directly from stream
        bool truncated = false;
        while (totalRead < toRead)
        {
            int read = _stream.Read(data, totalRead, toRead - totalRead);
            if (read == 0)
            {
                // The declared /Length overruns the file. Return what is
                // actually there rather than failing (#884).
                //
                // A wrong /Length is one of the most common forms of PDF damage,
                // and throwing here turned it into a whole-document failure at
                // OPEN time — the file could not be viewed at all. Other readers
                // take the bytes that exist and let the filter deal with the
                // shortfall.
                //
                // Truncating keeps the failure LOCAL: this one stream decodes
                // partially or not at all, while the rest of the document is
                // still readable. It also hands the shortfall to the layer that
                // can judge it — a truncated content stream renders what it can,
                // and a truncated image is caught by the sample-count guard in
                // #878 rather than being painted as fabricated ink.
                truncated = true;
                break;
            }
            totalRead += read;
        }

        if (truncated || totalRead != data.Length)
        {
            var actual = new byte[totalRead];
            Array.Copy(data, actual, totalRead);
            data = actual;
        }

        // If we consumed all buffered data, clear buffer for fresh reading
        if (_bufferPos >= _bufferLen)
        {
            _bufferPos = 0;
            _bufferLen = 0;
        }

        return data;
    }

    /// <summary>
    /// Recover malformed stream data by scanning to the next <c>endstream</c>
    /// marker. This is used only when /Length is absent, cannot be resolved, or
    /// is proved wrong by the following token. Valid streams still use
    /// <see cref="ReadStreamData(int)"/> so binary data containing the marker is
    /// governed by the declared length, as the PDF spec intends.
    /// </summary>
    internal byte[] ReadStreamDataUntilEndstream(int maxBytes = DefaultMaxRecoveredStreamBytes)
        => ReadStreamDataUntilEndstream(out _, maxBytes);

    /// <inheritdoc cref="ReadStreamDataUntilEndstream(int)"/>
    /// <param name="foundEndstream">
    /// False when EOF was reached without a marker, or the first marker belongs to a
    /// later object (#2572), i.e. the returned extent is a
    /// resynchronisation guess rather than a delimiter. Callers that also have a
    /// declared /Length use this to decide which of the two guesses to trust.
    /// </param>
    /// <param name="maxBytes">Recovery ceiling.</param>
    internal byte[] ReadStreamDataUntilEndstream(
        out bool foundEndstream,
        int maxBytes = DefaultMaxRecoveredStreamBytes)
    {
        foundEndstream = false;
        SkipStreamDataLineEnding();

        var output = new MemoryStream();
        ReadOnlySpan<byte> marker = "endstream"u8;
        int matched = 0;

        while (true)
        {
            int c = ReadByte();
            if (c == -1)
            {
                // EOF with no 'endstream' anywhere ahead: the stream is
                // unterminated. Return what was scanned, resynchronised at the
                // next object boundary, instead of throwing (#884).
                //
                // Throwing here condemned the whole document at open time over a
                // single unterminated stream — pdfium/bug_452455.pdf declares
                // /Length 536870911 on an object with no 'endstream' anywhere,
                // and "Unexpected end of file while scanning for endstream" was
                // the verbatim message. Recovering keeps the failure LOCAL: this
                // one stream decodes partially or not at all while the rest of
                // the document stays readable, the same trade as the
                // declared-length overrun in ReadStreamData.
                //
                // The resync bound is not cosmetic, and it is the part to keep.
                // Taking everything to EOF would fold the bytes of every FOLLOWING
                // object into this stream — including their text. For a REDACTION
                // tool that is a leak with a name: redaction removes a word from
                // the object that owns it, the swallowed second copy inside this
                // stream is a different object that no glyph pass ever looked at,
                // and the word ships in the saved file while excise reports
                // success. Stopping at the next 'endobj' or 'N M obj' header is
                // what a resynchronising reader does anyway, and it is what keeps
                // the recovered stream to its own body.
                return TrimAtObjectBoundary(output.ToArray());
            }

            output.WriteByte((byte)c);
            if (output.Length > maxBytes)
                throw new PdfParseException(
                    $"Recovered stream exceeded {maxBytes} bytes without an endstream marker");

            if ((byte)c == marker[matched])
            {
                matched++;
                if (matched == marker.Length)
                {
                    foundEndstream = true;
                    var bytes = output.ToArray();
                    int dataLength = bytes.Length - marker.Length;

                    // The EOL before endstream is PDF syntax, not stream data,
                    // when we recover by marker scan.
                    while (dataLength > 0 && (bytes[dataLength - 1] == '\n' || bytes[dataLength - 1] == '\r'))
                        dataLength--;

                    var data = new byte[dataLength];
                    Array.Copy(bytes, data, dataLength);

                    // #2572: a damaged 'endstream' sends the scan on to a later
                    // object's. That marker does not delimit this stream.
                    if (SwallowedObjectAt(data) >= 0)
                    {
                        foundEndstream = false;
                        return TrimAtObjectBoundary(data);
                    }
                    return data;
                }
            }
            else
            {
                matched = (byte)c == marker[0] ? 1 : 0;
            }
        }
    }

    /// <summary>
    /// Cut recovered stream bytes at the first following object boundary — a
    /// token-delimited <c>endobj</c>, or an <c>N M obj</c> indirect-object
    /// header. Used only when an unterminated stream was scanned all the way to
    /// EOF, so the alternative is keeping the remainder of the file as this
    /// stream's data. Returns the input unchanged when no boundary is found.
    ///
    /// This is a heuristic and it can fire early: binary stream data containing
    /// the bytes "endobj" or "7 0 obj" at a token boundary will be cut there,
    /// yielding a SHORT stream. That is accepted deliberately and only here —
    /// this path is reached only when the file contains no <c>endstream</c> at
    /// all, so there is no delimiter to be short of and every candidate extent
    /// is a guess. The alternative guess, taking everything to EOF, is worse for
    /// a redaction tool: it absorbs the following objects' text into a stream
    /// that no glyph pass examines. Short loses content that is visibly missing;
    /// long duplicates content that is invisibly present.
    /// </summary>
    private static byte[] TrimAtObjectBoundary(byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0 && !IsTokenBoundaryByte(bytes[i - 1]))
                continue;

            if (!MatchesKeywordAt(bytes, i, "endobj"u8) && !IsIndirectObjectHeaderAt(bytes, i))
                continue;

            var end = i;
            while (end > 0 && (bytes[end - 1] == '\n' || bytes[end - 1] == '\r'))
                end--;

            var trimmed = new byte[end];
            Array.Copy(bytes, trimmed, end);
            return trimmed;
        }

        return bytes;
    }

    /// <summary>
    /// #2572: where <paramref name="bytes"/> run past the end of their own object into
    /// the next one: an <c>endobj</c> followed by an <c>N M obj</c> header, or -1. Both
    /// are needed, since binary data can hold either by chance.
    /// </summary>
    internal static int SwallowedObjectAt(byte[] bytes)
    {
        for (var from = 0; ;)
        {
            var found = bytes.AsSpan(from).IndexOf("endobj"u8);
            if (found < 0) return -1;
            var at = from + found;
            from = at + "endobj"u8.Length;
            if ((at > 0 && !IsTokenBoundaryByte(bytes[at - 1])) || !MatchesKeywordAt(bytes, at, "endobj"u8))
                continue;
            var next = from;
            while (next < bytes.Length && Whitespace.Contains(bytes[next])) next++;
            if (IsIndirectObjectHeaderAt(bytes, next)) return at;
        }
    }

    private static bool IsTokenBoundaryByte(byte b)
        => Whitespace.Contains(b) || Delimiters.Contains(b);

    private static bool MatchesKeywordAt(byte[] bytes, int index, ReadOnlySpan<byte> keyword)
    {
        if (index + keyword.Length > bytes.Length)
            return false;

        for (int i = 0; i < keyword.Length; i++)
        {
            if (bytes[index + i] != keyword[i])
                return false;
        }

        var after = index + keyword.Length;
        return after == bytes.Length || IsTokenBoundaryByte(bytes[after]);
    }

    private static bool IsIndirectObjectHeaderAt(byte[] bytes, int index)
    {
        var pos = index;

        if (!ScanUnsignedInteger(bytes, ref pos) || !ScanWhitespace(bytes, ref pos))
            return false;
        if (!ScanUnsignedInteger(bytes, ref pos) || !ScanWhitespace(bytes, ref pos))
            return false;

        return MatchesKeywordAt(bytes, pos, "obj"u8);
    }

    private static bool ScanUnsignedInteger(byte[] bytes, ref int pos)
    {
        var start = pos;
        while (pos < bytes.Length && bytes[pos] is >= (byte)'0' and <= (byte)'9')
            pos++;

        // A plausible object number, not an arbitrary run of digits inside
        // binary data.
        return pos > start && pos - start <= 10;
    }

    private static bool ScanWhitespace(byte[] bytes, ref int pos)
    {
        var start = pos;
        while (pos < bytes.Length && Whitespace.Contains(bytes[pos]))
            pos++;
        return pos > start;
    }

    private void SkipStreamDataLineEnding()
    {
        // The spec requires EOL after the stream keyword. Some real-world files
        // insert horizontal whitespace before that EOL; skip it only when the
        // EOL is actually present so malformed no-EOL streams keep their data.
        var start = Position;
        var c = ReadByte();
        if (c == '\r')
        {
            c = ReadByte();
            // #2135: end of file (-1) is not a byte; unreading it at the start of the buffer threw a raw
            // InvalidOperationException out of PdfDocument.Open on a file truncated after the CR.
            if (c != '\n' && c != -1)
                UnreadByte();
            return;
        }

        if (c == '\n' || c == -1)
            return;

        if (IsHorizontalWhitespace(c))
        {
            while (IsHorizontalWhitespace(PeekByte()))
                ReadByte();

            c = ReadByte();
            if (c == '\r')
            {
                c = ReadByte();
                if (c != '\n' && c != -1)   // #2135: see above
                    UnreadByte();
                return;
            }

            if (c == '\n')
                return;

            Seek(start);
            return;
        }

        UnreadByte();
    }

    /// <summary>
    /// Skip whitespace and comments.
    /// </summary>
    private void SkipWhitespaceAndComments()
    {
        while (true)
        {
            int c = PeekByte();
            if (c == -1)
                return;

            if (Whitespace.Contains((byte)c))
            {
                ReadByte();
                continue;
            }

            if (c == '%')
            {
                // Skip comment to end of line
                while ((c = ReadByte()) != -1 && c != '\r' && c != '\n') { }
                continue;
            }

            break;
        }
    }

    /// <summary>
    /// An unescaped end of line in a literal string counts as one line feed, however the file spells it
    /// (ISO 32000-2 §7.3.4.2). Off, the string keeps the file's bytes: an encrypted string or an encryption
    /// key that a careless writer left a carriage return in must not change.
    /// </summary>
    internal bool ReadsLineEndsAsLineFeeds { get; set; }

    /// <summary>
    /// The regular characters ahead when the first of them can begin no token, such as a value in double quotes;
    /// otherwise null, with nothing read but white space and comments.
    /// </summary>
    internal byte[]? TryReadMisspelledValue()
    {
        SkipWhitespaceAndComments();
        var c = PeekByte();
        if (c == -1 || Delimiters.Contains((byte)c) || IsNumberStart(c) || char.IsAsciiLetter((char)c))
            return null;
        return Encoding.Latin1.GetBytes(ReadKeyword(Position).Value);
    }

    /// <summary>
    /// Read a literal string (parentheses-delimited).
    /// </summary>
    private PdfToken ReadLiteralString(long startPos)
    {
        var bytes = new List<byte>();
        int depth = 1;

        while (depth > 0)
        {
            int c = ReadByte();
            if (c == -1)
                throw new PdfParseException($"Unterminated literal string starting at {startPos}");

            if (c == '(')
            {
                depth++;
                bytes.Add((byte)c);
            }
            else if (c == ')')
            {
                depth--;
                if (depth > 0)
                    bytes.Add((byte)c);
            }
            else if (c == '\\')
            {
                // Escape sequence
                c = ReadByte();
                if (c == -1)
                    throw new PdfParseException($"Unterminated escape in literal string at {startPos}");

                switch (c)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '(': bytes.Add((byte)'('); break;
                    case ')': bytes.Add((byte)')'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    case '\r':
                        // Line continuation - skip \r and optional \n
                        if (PeekByte() == '\n')
                            ReadByte();
                        break;
                    case '\n':
                        // Line continuation - skip
                        break;
                    default:
                        // Check for octal escape (0-7)
                        if (c >= '0' && c <= '7')
                        {
                            int octal = c - '0';
                            for (int i = 0; i < 2; i++)
                            {
                                int next = PeekByte();
                                if (next >= '0' && next <= '7')
                                {
                                    ReadByte();
                                    octal = octal * 8 + (next - '0');
                                }
                                else
                                    break;
                            }
                            bytes.Add((byte)(octal & 0xFF));
                        }
                        else
                        {
                            // Unknown escape, just include the character
                            bytes.Add((byte)c);
                        }
                        break;
                }
            }
            else if (c == '\r' && ReadsLineEndsAsLineFeeds)
            {
                if (PeekByte() == '\n')
                    ReadByte();
                bytes.Add((byte)'\n');
            }
            else
            {
                bytes.Add((byte)c);
            }
        }

        // Return as string for the token, but could also be interpreted as bytes
        string value = Encoding.GetEncoding("ISO-8859-1").GetString(bytes.ToArray());
        return new PdfToken(PdfTokenType.LiteralString, value, startPos);
    }

    /// <summary>
    /// Read a hex string (angle bracket delimited).
    /// </summary>
    private PdfToken ReadHexString(long startPos)
    {
        var sb = new StringBuilder();

        while (true)
        {
            int c = ReadByte();
            if (c == -1)
                throw new PdfParseException($"Unterminated hex string starting at {startPos}");

            if (c == '>')
                break;

            // Skip whitespace in hex strings
            if (Whitespace.Contains((byte)c))
                continue;

            if (!IsHexDigit(c))
                throw new PdfParseException($"Invalid hex digit '{(char)c}' in hex string at {Position}");

            sb.Append((char)c);
        }

        return new PdfToken(PdfTokenType.HexString, sb.ToString(), startPos);
    }

    /// <summary>
    /// Read a name token.
    /// </summary>
    private PdfToken ReadName(long startPos)
    {
        var sb = new StringBuilder();

        while (true)
        {
            int c = PeekByte();
            if (c == -1 || Whitespace.Contains((byte)c) || Delimiters.Contains((byte)c))
                break;

            ReadByte();

            // Handle #XX escape sequences. A # without two digits is part of the name, as before PDF 1.2.
            if (c == '#')
            {
                int h1 = PeekByte();
                if (h1 == -1 || !IsHexDigit(h1))
                {
                    sb.Append('#');
                    continue;
                }
                ReadByte();
                int h2 = PeekByte();
                if (h2 == -1 || !IsHexDigit(h2))
                {
                    sb.Append('#').Append((char)h1);
                    continue;
                }
                ReadByte();

                int value = (HexValue(h1) << 4) | HexValue(h2);
                sb.Append((char)value);
            }
            else
            {
                sb.Append((char)c);
            }
        }

        return new PdfToken(PdfTokenType.Name, sb.ToString(), startPos);
    }

    /// <summary>
    /// Read a number (integer or real).
    /// </summary>
    private PdfToken ReadNumberOrKeyword(long startPos)
    {
        var sb = new StringBuilder();
        bool hasDecimal = false;
        bool hasExponent = false;

        // First character might be sign or digit or decimal
        int first = PeekByte();
        if (first == '+' || first == '-')
        {
            sb.Append((char)ReadByte());
        }

        // Check if it starts with a decimal point
        if (PeekByte() == '.')
        {
            hasDecimal = true;
            sb.Append((char)ReadByte());
        }

        // Read digits and possible decimal point
        while (true)
        {
            int c = PeekByte();
            if (c >= '0' && c <= '9')
            {
                sb.Append((char)ReadByte());
            }
            else if (c == '.' && !hasDecimal)
            {
                hasDecimal = true;
                sb.Append((char)ReadByte());
            }
            else if ((c == 'e' || c == 'E') && !hasExponent)
            {
                // Scientific notation (rare in PDFs but valid)
                hasExponent = true;
                hasDecimal = true; // Treat as real
                sb.Append((char)ReadByte());
                // Optional sign after exponent
                int next = PeekByte();
                if (next == '+' || next == '-')
                    sb.Append((char)ReadByte());
            }
            else
            {
                break;
            }
        }

        string value = sb.ToString();

        // Check if it's actually a number or might be a keyword
        if (value.Length == 0 || value == "+" || value == "-" || value == ".")
        {
            // Not a valid number, try to read as keyword
            Seek(startPos);
            return ReadKeyword(startPos);
        }

        var type = hasDecimal ? PdfTokenType.Real : PdfTokenType.Integer;
        return new PdfToken(type, value, startPos);
    }

    /// <summary>
    /// Read a keyword.
    /// </summary>
    private PdfToken ReadKeyword(long startPos)
    {
        var sb = new StringBuilder();

        while (true)
        {
            int c = PeekByte();
            if (c == -1 || Whitespace.Contains((byte)c) || Delimiters.Contains((byte)c))
                break;

            sb.Append((char)ReadByte());
        }

        return new PdfToken(PdfTokenType.Keyword, sb.ToString(), startPos);
    }

    /// <summary>
    /// Read a comment.
    /// </summary>
    private PdfToken ReadComment(long startPos)
    {
        var sb = new StringBuilder();

        while (true)
        {
            int c = ReadByte();
            if (c == -1 || c == '\r' || c == '\n')
                break;
            sb.Append((char)c);
        }

        return new PdfToken(PdfTokenType.Comment, sb.ToString(), startPos);
    }

    #region Byte Reading

    private int ReadByte()
    {
        if (_bufferPos >= _bufferLen)
        {
            _bufferLen = _stream.Read(_buffer, 0, BufferSize);
            _bufferPos = 0;
            if (_bufferLen == 0)
                return -1;
        }
        return _buffer[_bufferPos++];
    }

    private int PeekByte()
    {
        if (_bufferPos >= _bufferLen)
        {
            _bufferLen = _stream.Read(_buffer, 0, BufferSize);
            _bufferPos = 0;
            if (_bufferLen == 0)
                return -1;
        }
        return _buffer[_bufferPos];
    }

    private void UnreadByte()
    {
        if (_bufferPos > 0)
            _bufferPos--;
        else
            throw new InvalidOperationException("Cannot unread at start of buffer");
    }

    #endregion

    #region Character Classification

    private static bool IsNumberStart(int c) =>
        (c >= '0' && c <= '9') || c == '+' || c == '-' || c == '.';

    private static bool IsHorizontalWhitespace(int c) =>
        c is 0 or 9 or 12 or 32;


    private static bool IsHexDigit(int c) =>
        (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');

    private static int HexValue(int c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        throw new ArgumentException($"Invalid hex digit: {(char)c}");
    }

    #endregion

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsStream)
            _stream.Dispose();
    }
}

/// <summary>
/// Exception thrown when PDF parsing fails.
/// </summary>
public class PdfParseException : Exception
{
    public PdfParseException(string message) : base(message) { }
    public PdfParseException(string message, Exception inner) : base(message, inner) { }

    /// <summary>
    /// True when this exception reports one of excise's own RESOURCE GUARDS
    /// tripping (recursion depth, allocation bounds) rather than a producer
    /// malformation in the file.
    /// </summary>
    /// <remarks>
    /// The distinction exists because the two want opposite handling (#973).
    /// A malformed object is recovered from — <c>PdfDocument.GetObject</c>
    /// degrades it to the null object so one bad fragment costs only that
    /// fragment. A guard trip must NOT be recovered from that way: the guard
    /// fires on hostile input, and turning it into "this object is null"
    /// would let a crafted file make objects disappear silently and at scale,
    /// which for a redaction tool is the wrong direction to fail in. It also
    /// destroys the diagnostic — the caller learns "could not load catalog"
    /// instead of "maximum nesting depth exceeded".
    ///
    /// Deliberately a PROPERTY and not a subclass: the adversarial-input
    /// contract (#969/#971) asserts <c>BeOfType&lt;PdfParseException&gt;()</c>,
    /// which is an exact-type check that a derived class would break.
    /// </remarks>
    public bool IsResourceGuard { get; init; }
}

/// <summary>
/// Thrown when an encrypted PDF is opened but excise cannot build a security
/// handler for it: a missing or unreadable <c>/Encrypt</c> dictionary, an
/// unsupported security handler or revision, or a wrong or missing
/// password (<see cref="PdfPasswordException"/>). Its streams would read as ciphertext, and extraction and
/// redaction would find nothing yet report success. Callers can set
/// <see cref="Excise.Core.Document.PdfOpenOptions.AllowEncrypted"/> to inspect such a
/// file anyway, accepting the ciphertext.
/// </summary>
public class PdfEncryptionNotSupportedException : Exception
{
    public PdfEncryptionNotSupportedException(string message) : base(message) { }
}

/// <summary>
/// The file needs a password: none was given, or the one given is neither the user's nor the owner's (#2779).
/// </summary>
public sealed class PdfPasswordException : PdfEncryptionNotSupportedException
{
    public PdfPasswordException(string message) : base(message) { }
}
