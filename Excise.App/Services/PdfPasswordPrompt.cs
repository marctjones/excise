using System;
using Excise.Core.Parsing;

namespace Excise.App.Services;

/// <summary>Identifies supported password-entry failures for open and Combine (#1947).</summary>
internal static class PdfPasswordPrompt
{
    internal static bool IsPasswordVerificationFailure(Exception exception)
        => exception is PdfPasswordException;
}
