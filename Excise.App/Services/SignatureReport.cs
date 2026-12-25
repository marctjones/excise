using System;
using System.Collections.Generic;
using System.Globalization;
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

    /// <summary>Intact and the issuer is recognised, but a certificate has expired since (#2701).</summary>
    CertificateExpired,

    /// <summary>Intact and the issuer is recognised, but the file has its word that it cancelled the certificate.</summary>
    CertificateCancelled,

    /// <summary>Intact, but this computer does not recognise who issued the certificate.</summary>
    SignerNotConfirmed,

    /// <summary>Intact, but the certificate was issued for something else, such as a website (#2713).</summary>
    NotForSigning,

    /// <summary>Intact, but someone signed after a signer who had allowed no changes (#2714).</summary>
    SignedThoughLocked,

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
    /// <summary>Who signed, or the service whose seal it is.</summary>
    internal string? Signer => Result.SealedBy ?? Result.SignerName;

    /// <summary>Why the signer is not confirmed, to go inside a sentence.</summary>
    internal string Doubt
    {
        get
        {
            var certificate = Result.SealedBy != null ? "the seal's certificate"
                : Signer is { } name ? $"{name}'s certificate" : "the signer's certificate";
            if (Result.IsForAnotherPurpose)
                return $"{certificate} was not issued for {(Result.IsTimestamp ? "timestamps" : "signing documents")}";
            if (Result is { IsCertificateCancelled: true, Cancellation.CancelledOn: { } cancelled })
                return string.Create(CultureInfo.CurrentCulture, $"{certificate} was cancelled by its issuer on {cancelled.ToLocalTime():d}");
            var expired = Result.ExpiredOn is { } date
                ? string.Create(CultureInfo.CurrentCulture, $"expired on {date.ToLocalTime():d}") : null;
            if (expired != null && Result.IsIssuerRecognised)
                return Result.IsIssuerExpired ? $"the certificate of the issuer of {certificate} {expired}" : $"{certificate} {expired}";
            var unknown = $"this computer does not recognise who issued {certificate}";
            return expired == null || Result.IsIssuerExpired ? unknown : $"{unknown}, which {expired}";
        }
    }

    /// <summary>The change a signer had ruled out, as a sentence (#2714); empty for none.</summary>
    internal string BrokenLimit
    {
        get
        {
            var changes = Result.BeforeNext.BreaksLimit ? Result.BeforeNext : Result.AfterLast;
            var isLocked = Finding == SignatureFinding.SignedThoughLocked;
            if (!changes.BreaksLimit && !isLocked)
                return "";
            // A name is only given as a fact when the certificate is recognised.
            var by = changes.LimitedBy != null && changes.LimitedBy != Signer ? "An earlier signer"
                : Result.State == SignatureVerificationState.ValidTrusted && Signer is { } name ? name : "The signer";
            return changes.Limit == ChangeLimit.FillingAndSigning
                ? $"{by} allowed only filling in and signing, but something else was added."
                : $"{by} allowed no changes after signing, but {(isLocked ? "someone signed the file again" : "something was added")}.";
        }
    }

    /// <summary>What holds, and what does not, for the notice and the window.</summary>
    internal string Sentence
    {
        get
        {
            var isSeal = Result.SealedBy != null;
            var intact = (isSeal, Result.CoversWholeDocument || (isSeal && Result.IsFollowedOnlyByEvidence)) switch
            {
                (false, true) => "The file has not changed since signing",
                (false, false) => "What was signed has not changed",
                (true, true) => $"The file has not changed since {Signer} sealed it",
                (true, false) => $"What {Signer} sealed has not changed",
            };
            var doubt = Result.State == SignatureVerificationState.ValidTrusted ? "" : $", and {Doubt}";
            var after = isSeal ? $"after {Signer} sealed it" : "after this signature";
            var sentence = Finding switch
            {
                SignatureFinding.Confirmed or SignatureFinding.FilledInAsAllowed or SignatureFinding.FilledInUnasked
                    when isSeal => $"{intact}.",
                // An earlier signer's part is intact, but the file has the later signatures in it too.
                SignatureFinding.Confirmed or SignatureFinding.FilledInAsAllowed or SignatureFinding.FilledInUnasked
                    when !Result.CoversWholeDocument => "What was signed has not changed.",
                SignatureFinding.Confirmed => "Not changed since signing.",
                SignatureFinding.CertificateExpired or SignatureFinding.CertificateCancelled
                    or SignatureFinding.SignerNotConfirmed or SignatureFinding.NotForSigning =>
                    $"{intact}, but {Doubt}.",
                SignatureFinding.SignedThoughLocked => $"{intact}{doubt}.",
                SignatureFinding.BoxAddedByNext =>
                    $"The next signer added a signature box {after}{doubt}. Check that the box hides nothing.",
                SignatureFinding.AnswerChangedByNext => $"{intact}{doubt}.",
                SignatureFinding.AddedToBeforeNext =>
                    $"Something was added to the file {after} and before the next signature{doubt}.",
                SignatureFinding.AddedTo => $"Something was added to the file {after}{doubt}.",
                SignatureFinding.DoesNotMatch =>
                    $"The file changed after {Signer ?? "it"} {(Signer == null ? "was signed" : "signed it")}, or the signature is damaged.",
                _ => $"Excise could not check it: {Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(Result.StatusMessage).TrimEnd('.')}.",
            };
            return string.Join(' ', new[] { sentence, isSeal ? "The seal does not show who signed." : "", BrokenLimit, Answers("The next signer filled in", Result.BeforeNext.FilledIn),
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
        Signatures = inOrder.Select((r, i) => new CheckedSignature(r, Find(
            r, isLast: ReferenceEquals(r, last), isSignedAgain: i + 1 < inOrder.Count && !inOrder[i + 1].IsTimestamp))).ToList();
        (Severity, Title, Message) = Summarize(Signatures);
    }

    internal IReadOnlyList<CheckedSignature> Signatures { get; }

    internal NoticeSeverity Severity { get; }

    internal string Title { get; }

    internal string Message { get; }

    /// <param name="isLast">Nobody signed after it.</param>
    /// <param name="isSignedAgain">The next signature is a person's, not a timestamp.</param>
    private static SignatureFinding Find(SignatureVerificationResult result, bool isLast, bool isSignedAgain) => result.State switch
    {
        SignatureVerificationState.Invalid => SignatureFinding.DoesNotMatch,
        SignatureVerificationState.Indeterminate => SignatureFinding.CouldNotCheck,
        _ when isLast && !result.CoversWholeDocument && !result.IsFollowedOnlyByEvidence => SignatureFinding.AddedTo,
        _ when !isLast && result.BeforeNext.Addition == AdditionBeforeNextSignature.Other => SignatureFinding.AddedToBeforeNext,
        _ when !isLast && isSignedAgain && result.BeforeNext.Limit == ChangeLimit.NoChanges => SignatureFinding.SignedThoughLocked,
        _ when !isLast && result.BeforeNext.ChangedAnswers.Count > 0 => SignatureFinding.AnswerChangedByNext,
        _ when !isLast && result.BeforeNext.Addition == AdditionBeforeNextSignature.SignatureBox => SignatureFinding.BoxAddedByNext,
        SignatureVerificationState.ValidTrusted when !isLast && result.BeforeNext.FilledIn.Count > 0 =>
            result.BeforeNext.IsFillingAllowed ? SignatureFinding.FilledInAsAllowed : SignatureFinding.FilledInUnasked,
        SignatureVerificationState.ValidTrusted => SignatureFinding.Confirmed,
        _ when result.IsForAnotherPurpose => SignatureFinding.NotForSigning,
        _ when result.IsCertificateCancelled => SignatureFinding.CertificateCancelled,
        _ when result is { ExpiredOn: not null, IsIssuerRecognised: true } => SignatureFinding.CertificateExpired,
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
        var signedBy = SignatureText.SignedBy(
            people.Where(s => s.Result.SealedBy == null).Select(s => s.Signer ?? "someone").ToList(),
            people.Select(s => s.Result.SealedBy).OfType<string>().ToList());
        var isOnlySealed = people.Count > 0 && people.All(s => s.Result.SealedBy != null);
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
                        $"{first} signed an earlier version. The file was added to before {next} signed it. {worst.BrokenLimit}".TrimEnd())),
            SignatureFinding.SignedThoughLocked =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? $"{signedBy}, after the file was locked" : "Signed again after the file was locked",
                    worst.Sentence),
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
            SignatureFinding.CertificateExpired or SignatureFinding.CertificateCancelled =>
                (NoticeSeverity.Warning,
                    (isOnlySealed ? signedBy : "Signed")
                        + (worst.Finding == SignatureFinding.CertificateExpired ? ", certificate expired" : ", certificate cancelled"),
                    isOne ? worst.Sentence : $"The file has not changed since the last signature, but {worst.Doubt}."),
            SignatureFinding.NotForSigning when !isOne =>
                (NoticeSeverity.Warning, "Signed, not every signer confirmed",
                    $"The file has not changed since the last signature, but {worst.Doubt}."),
            SignatureFinding.SignerNotConfirmed or SignatureFinding.NotForSigning =>
                (NoticeSeverity.Warning, isOne ? "Signed, signer not confirmed" : "Signed, not every signer confirmed",
                    isOne ? worst.Sentence
                        : "The file has not changed since the last signature, but this computer does not recognise who issued every certificate."),
            _ => (NoticeSeverity.Success, signedBy, isOne || !signatures[^1].Result.CoversWholeDocument ? worst.Sentence : LastCoversAll),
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
