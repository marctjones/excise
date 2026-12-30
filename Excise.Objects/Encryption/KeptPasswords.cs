namespace Excise.Objects.Encryption;

/// <summary>
/// The passwords of an encrypted file as its <c>/Encrypt</c> dictionary holds them, for a save that has to keep
/// both though only one of them is known (#2779, #2967).
/// </summary>
internal abstract record KeptPasswords
{
    /// <summary>
    /// V=5: the file key, and the entries that lock it with each password. The copy has the same key and entries.
    /// </summary>
    internal sealed record Entries(int R, byte[] FileKey, byte[] U, byte[] O, byte[] UE, byte[] OE) : KeptPasswords;

    /// <summary>
    /// Up to R=4: <c>/O</c>, which is made of the two passwords and nothing else, and the user's password. The
    /// copy gets a key of its own from them, so it can have another <c>/ID</c> and other permissions.
    /// </summary>
    internal sealed record OwnerEntry(int V, int R, int KeyBytes, byte[] O, byte[] UserPassword) : KeptPasswords
    {
        /// <summary>
        /// <c>/O</c> is made in the same way for RC4 with 128 bits and for AES-128, so such a file becomes an AES-128
        /// one. With a shorter key it is not, and the copy has to stay with RC4.
        /// </summary>
        internal bool StaysRc4 => R < 3 || KeyBytes < 16;
    }
}
