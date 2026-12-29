using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="SignatureNoticeViewModel"/> needs from the window's view-model (#2666).</summary>
internal interface ISignatureNoticeHost
{
    /// <summary>The PDF on disk that is checked: for an opened image, its converted copy.</summary>
    string WorkingFilePath { get; }

    /// <summary>The <c>.p7m</c> file the open PDF was taken out of; null for none.</summary>
    string? SignedFilePath { get; }

    /// <summary>How many signatures the opened file holds that Excise cannot check, such as those of an XPS or OFD document.</summary>
    int UncheckedSignatures { get; }

    /// <summary>The file the user opened or saved, as a PDF, for the name of a signed version.</summary>
    string DocumentPath { get; }

    /// <summary>Go to a 0-based page as a jump, so Go Back returns (#2314).</summary>
    void JumpToPage(int pageIndex);

    /// <summary>Open a file, asking first when that would replace unsaved changes. A failure is thrown.</summary>
    Task OpenPathAsync(string path);
}
