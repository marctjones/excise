namespace Excise.Objects;

/// <summary>
/// Thrown when an encrypted PDF is opened but excise cannot build a security
/// handler for it: a missing or unreadable <c>/Encrypt</c> dictionary, an
/// unsupported security handler or revision, or a wrong or missing
/// password (<see cref="PdfPasswordException"/>). Its streams would read as ciphertext, and extraction and
/// redaction would find nothing yet report success. Callers can set
/// <c>PdfOpenOptions.AllowEncrypted</c> to inspect such a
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
