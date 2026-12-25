using System;
using System.IO;

namespace Excise.App.SingleView;

/// <summary>
/// Documents that have an address and no path, as Android's do (#2679). Excise.Android supplies
/// them. Any call may take as long as the app that keeps the document does, so none belongs on
/// the UI thread, and any may fail.
/// </summary>
internal interface IContentDocuments
{
    string NameOf(string address);

    bool CanWrite(string address);

    /// <summary>
    /// Ask to be let in again after a restart. False when the app that keeps the document allows it
    /// only this once, as mail apps do.
    /// </summary>
    bool Keep(string address);

    /// <summary>Give up what <see cref="Keep"/> got.</summary>
    void Forget(string address);

    Stream OpenRead(string address);

    /// <summary>
    /// Replace the document with <paramref name="content"/>. There is no way to do it in one step:
    /// from <paramref name="opened"/> until this returns, the old document is gone and the new one
    /// is not all there.
    /// </summary>
    void Write(string address, Stream content, Action opened);

    /// <summary>Delete the document if it is empty, as one just made to be saved into is.</summary>
    void DeleteIfEmpty(string address);

    /// <summary>The folder for files to share. Other apps can be let into nothing outside it.</summary>
    string ShareFolder { get; }

    /// <summary>
    /// Show the user the apps that take a PDF, and let the one they pick read the file at
    /// <paramref name="path"/>, in <see cref="ShareFolder"/>. Returns at once.
    /// </summary>
    void Share(string path);
}
