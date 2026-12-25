using System;
using System.Collections.Generic;
using System.Linq;
using Excise.App.Models;
using Excise.Core.Signatures;

namespace Excise.App.Services;

/// <summary>What one certificate signature comes to, from the least to the most serious.</summary>
internal enum SignatureFinding
{
    Confirmed,

    /// <summary>Confirmed, and the next signer filled in fields, as a signer had allowed (#2719).</summary>
    FilledInAsAllowed,

    /// <summary>Confirmed, and the next signer filled in fields. Nobody had said whether that was allowed (#2719).</summary>
    FilledInUnasked,

    /// <summary>Intact, but this computer does not recognise who issued the certificate.</summary>
    SignerNotConfirmed,

    /// <summary>Intact, but the certificate was issued for something else, such as a website (#2713).</summary>
    NotForSigning,

    /// <summary>Intact, but the next signer put a box on a page this one had already signed (#2712).</summary>
    BoxAddedByNext,

    /// <summary>Intact, but the next signer changed an answer this one had signed (#2719).</summary>
    AnswerChangedByNext,

    /// <summary>Intact, but something was added before the next signature, which covers it (#2712).</summary>
    AddedToBeforeNext,

    /// <summary>Intact, and the file has more in it than the last signature covers.</summary>
    AddedTo,

    CouldNotCheck,
    DoesNotMatch,
}

/// <summary>One signature and its finding.</summary>
internal sealed record CheckedSignature(SignatureVerificationResult Result, SignatureFinding Finding)
{
    internal string? Signer => Result.SignerName;

    /// <summary>Why the signer is not confirmed, to go inside a sentence.</summary>
    internal string Doubt
    {
        get
        {
            var certificate = Signer is { } name ? $"{name}'s certificate" : "the signer's certificate";
            return Result.IsForAnotherPurpose
                ? $"{certificate} was not issued for {(Result.IsTimestamp ? "timestamps" : "signing documents")}"
                : $"this computer does not recognise who issued {certificate}";
        }
    }

    /// <summary>What holds, and what does not, for the notice and the window.</summary>
    internal string Sentence
    {
        get
        {
            var intact = Result.CoversWholeDocument ? "The file has not changed since signing" : "What was signed has not changed";
            var doubt = Result.State == SignatureVerificationState.ValidTrusted ? "" : $", and {Doubt}";
            var sentence = Finding switch
            {
                // An earlier signer's part is intact, but the file has the later signatures in it too.
                SignatureFinding.Confirmed or SignatureFinding.FilledInAsAllowed or SignatureFinding.FilledInUnasked
                    when !Result.CoversWholeDocument => "What was signed has not changed.",
                SignatureFinding.Confirmed => "Not changed since signing.",
                SignatureFinding.SignerNotConfirmed or SignatureFinding.NotForSigning => $"{intact}, but {Doubt}.",
                SignatureFinding.BoxAddedByNext =>
                    $"The next signer added a signature box after this signature{doubt}. Check that the box hides nothing.",
                SignatureFinding.AnswerChangedByNext => $"{intact}{doubt}.",
                SignatureFinding.AddedToBeforeNext =>
                    $"Something was added to the file after this signature and before the next one{doubt}.",
                SignatureFinding.AddedTo => $"Something was added to the file after this signature{doubt}.",
                SignatureFinding.DoesNotMatch =>
                    $"The file changed after {Signer ?? "it"} {(Signer == null ? "was signed" : "signed it")}, or the signature is damaged.",
                _ => $"Excise could not check it: {Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(Result.StatusMessage).TrimEnd('.')}.",
            };
            return string.Join(' ', new[] { sentence, Answers("The next signer filled in", Result.BeforeNext.FilledIn),
                Answers("The next signer changed", Result.BeforeNext.ChangedAnswers) }.Where(s => s.Length > 0));
        }
    }

    private const int NamesShown = 5;

    private static string Answers(string what, IReadOnlyList<string> fields)
    {
        if (fields.Count == 0)
            return "";
        var names = string.Join(", ", fields.Take(NamesShown).Select(Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay));
        return fields.Count > NamesShown ? $"{what}: {names} and {fields.Count - NamesShown} more." : $"{what}: {names}.";
    }
}

/// <summary>
/// The certificate signatures of a file, checked (#2558), in the order they were made, with the notice
/// that sums them up.
/// </summary>
/// <remarks>
/// A signature that is intact but no longer covers the whole file is not "unchanged": what was added
/// later can cover what was signed, so that is said before whether the signer is recognised.
/// </remarks>
internal sealed class SignatureReport
{
    internal SignatureReport(IEnumerable<SignatureVerificationResult> results)
    {
        var inOrder = results.OrderBy(r => r.SignedLength).ToList();
        // A timestamp is a service's word for the date. It is no signer, so the last person's signature counts.
        var last = inOrder.FindLast(r => !r.IsTimestamp) ?? inOrder.LastOrDefault();
        Signatures = inOrder.Select(r => new CheckedSignature(r, Find(r, isLast: ReferenceEquals(r, last)))).ToList();
        (Severity, Title, Message) = Summarize(Signatures);
    }

    internal IReadOnlyList<CheckedSignature> Signatures { get; }

    internal NoticeSeverity Severity { get; }

    internal string Title { get; }

    internal string Message { get; }

    private static SignatureFinding Find(SignatureVerificationResult result, bool isLast) => result.State switch
    {
        SignatureVerificationState.Invalid => SignatureFinding.DoesNotMatch,
        SignatureVerificationState.Indeterminate => SignatureFinding.CouldNotCheck,
        _ when isLast && !result.CoversWholeDocument => SignatureFinding.AddedTo,
        _ when !isLast && result.BeforeNext.Addition == AdditionBeforeNextSignature.Other => SignatureFinding.AddedToBeforeNext,
        _ when !isLast && result.BeforeNext.ChangedAnswers.Count > 0 => SignatureFinding.AnswerChangedByNext,
        _ when !isLast && result.BeforeNext.Addition == AdditionBeforeNextSignature.SignatureBox => SignatureFinding.BoxAddedByNext,
        SignatureVerificationState.ValidTrusted when !isLast && result.BeforeNext.FilledIn.Count > 0 =>
            result.BeforeNext.IsFillingAllowed ? SignatureFinding.FilledInAsAllowed : SignatureFinding.FilledInUnasked,
        SignatureVerificationState.ValidTrusted => SignatureFinding.Confirmed,
        _ when result.IsForAnotherPurpose => SignatureFinding.NotForSigning,
        _ => SignatureFinding.SignerNotConfirmed,
    };

    private static (NoticeSeverity, string, string) Summarize(IReadOnlyList<CheckedSignature> signatures)
    {
        if (signatures.Count == 0)
            return (NoticeSeverity.Informational, "No certificate signatures", "Nobody signed this file with a certificate.");

        var people = signatures.Where(s => !s.Result.IsTimestamp).ToList();
        var worst = signatures.MaxBy(s => s.Finding)!;
        if (people.Count == 0 && worst.Finding == SignatureFinding.Confirmed)
            return (NoticeSeverity.Success, "Dated by a timestamp service", worst.Sentence);
        var isOne = people.Count <= 1;
        var signedBy = SignatureText.SignedBy(people.Select(s => s.Signer ?? "someone").ToList());
        return worst.Finding switch
        {
            SignatureFinding.DoesNotMatch =>
                (NoticeSeverity.Error, isOne ? "Signature does not match" : "A signature does not match", worst.Sentence),
            SignatureFinding.CouldNotCheck =>
                (NoticeSeverity.Warning, isOne ? "Signature could not be checked" : "A signature could not be checked", worst.Sentence),
            // A name is only given as a fact when the certificate is recognised.
            SignatureFinding.AddedTo =>
                (NoticeSeverity.Warning,
                    signatures.Any(s => s.Finding == SignatureFinding.SignerNotConfirmed || s.Result.State != SignatureVerificationState.ValidTrusted)
                        ? "Signed, then added to" : $"{signedBy}, then added to",
                    worst.Sentence),
            SignatureFinding.AddedToBeforeNext =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? $"{signedBy}, added to in between" : "Signed, added to in between",
                    BetweenSignatures(signatures, worst, (first, next) =>
                        $"{first} signed an earlier version. The file was added to before {next} signed it.")),
            SignatureFinding.AnswerChangedByNext =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? $"{signedBy}, with a changed answer" : "Signed, with a changed answer",
                    BetweenSignatures(signatures, worst, (first, next) =>
                        $"{next} changed {Count(worst.Result.BeforeNext.ChangedAnswers, "answer")} that {(worst.Result.BeforeNext.ChangedAnswers.Count == 1 ? "was" : "were")} there when {first} signed.")),
            SignatureFinding.FilledInUnasked =>
                (NoticeSeverity.Informational, signedBy, BetweenSignatures(signatures, worst, (first, next) =>
                    $"{next} filled in {Count(worst.Result.BeforeNext.FilledIn, "field")} after {first} signed. {first}'s signature does not say whether that was allowed.")),
            SignatureFinding.FilledInAsAllowed =>
                (NoticeSeverity.Success, signedBy, BetweenSignatures(signatures, worst, (_, next) =>
                    $"{next} filled in {Count(worst.Result.BeforeNext.FilledIn, "field")} before signing, as allowed.")),
            SignatureFinding.BoxAddedByNext =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? signedBy : "Signed, not every signer confirmed",
                    BetweenSignatures(signatures, worst, (first, next) =>
                        $"{next}'s signature box was added after {first} signed. Check that it hides nothing.")),
            SignatureFinding.NotForSigning when !isOne =>
                (NoticeSeverity.Warning, "Signed, not every signer confirmed",
                    $"The file has not changed since the last signature, but {worst.Doubt}."),
            SignatureFinding.SignerNotConfirmed or SignatureFinding.NotForSigning =>
                (NoticeSeverity.Warning, isOne ? "Signed, signer not confirmed" : "Signed, not every signer confirmed",
                    isOne ? worst.Sentence
                        : "The file has not changed since the last signature, but this computer does not recognise who issued every certificate."),
            _ => (NoticeSeverity.Success, signedBy, isOne ? worst.Sentence : LastCoversAll),
        };
    }

    private static string Count(IReadOnlyList<string> fields, string noun) =>
        fields.Count == 1 ? $"1 {noun}" : $"{fields.Count} {noun}s";

    private static bool IsEveryoneConfirmed(IReadOnlyList<CheckedSignature> signatures) =>
        signatures.All(s => s.Result.State == SignatureVerificationState.ValidTrusted);

    /// <summary>
    /// Name the two signers an addition is between. A name is only given as a fact when both certificates
    /// are recognised, and a timestamp service is nobody.
    /// </summary>
    private static string BetweenSignatures(
        IReadOnlyList<CheckedSignature> signatures, CheckedSignature first, Func<string, string, string> named)
    {
        var next = signatures.SkipWhile(s => !ReferenceEquals(s, first)).Skip(1).FirstOrDefault();
        return next != null && IsEveryoneConfirmed(signatures) && !first.Result.IsTimestamp && !next.Result.IsTimestamp
            && first.Signer is { } a && next.Signer is { } b
            ? named(a, b)
            : first.Sentence;
    }

    private const string LastCoversAll = "The last signature covers the whole file.";
}
