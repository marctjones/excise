using System;
using Excise.Objects.Parsing;

namespace Excise.Core.Tests.Parsing;

// The graceful-exception set, kept free of xunit so Excise.Fuzz compiles this same file
// (#2115): the fuzzer and the regression tests must agree on what a finding is.
internal static partial class AdversarialInputContract
{
    /// <summary>
    /// Exception types that indicate a *handled* malformed-input condition
    /// rather than a missing guard. Deliberately the same set as
    /// <c>ParserFuzzTests</c>'s — widening it here would silently
    /// weaken the older gate's sibling.
    /// </summary>
    public static bool IsGraceful(Exception ex) =>
        ex is PdfParseException
        || ex is PdfEncryptionNotSupportedException
        || ex is NotSupportedException          // e.g. unknown stream filter
        || ex is System.IO.EndOfStreamException  // truncated stream
                                                 // PdfPage's strict content-stream read refuses an image-only filter
                                                 // (/JBIG2Decode) on a page content stream by design, and that refusal
                                                 // is itself pinned by PdfPageTests (`strictRead.Should()
                                                 // .Throw<InvalidDataException>()`). It is a documented decision about
                                                 // a well-understood document, not a missing guard — the one addition
                                                 // to #352's set, made because the fuzzer reached an EXISTING contract
                                                 // rather than because the fuzzer was inconvenient.
        || ex is System.IO.InvalidDataException
        // Likewise pinned, by PdfPageTests
        // (`strictRead.Should().Throw<InvalidOperationException>()
        // .WithMessage("Stream could not be decoded*")`): a strict read of a
        // malformed FILTERED content stream refuses by design.
        //
        // Matched on the MESSAGE deliberately. InvalidOperationException is a
        // generic CLR type and blanket-accepting it would let every genuine
        // invalid-state bug through this gate — the exact hole the contract
        // exists to close. Narrow and brittle beats wide and quiet; if the
        // message changes, this line failing is the correct outcome.
        //
        // (Arguably the product should raise PdfParseException there — an
        // undecodable stream is a document problem, and "Call Decode() first"
        // is an internal API-contract message leaking to end users. That is a
        // caller-visible change to a pinned contract, so it is recorded on
        // #974 rather than made silently here.)
        || (ex is InvalidOperationException
            && ex.Message.StartsWith("Stream could not be decoded", StringComparison.Ordinal));
}
