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
            var certificate = Result.SealedBy != null ? Strings.TheSealsCertificate
                : Signer is { } name ? UiText.Format(Strings.SCertificate, name) : Strings.TheSignersCertificate;
            if (Result.IsForAnotherPurpose)
                return Result.IsTimestamp ? UiText.Format(Strings.WasNotIssuedForTimestamps, certificate) : UiText.Format(Strings.WasNotIssuedForSigningDocuments, certificate);
            if (Result is { IsCertificateCancelled: true, Cancellation.CancelledOn: { } cancelled })
                return UiText.Format(Strings.WasCancelledByItsIssuerOn, certificate, cancelled.ToLocalTime());
            var expired = Result.ExpiredOn is { } date
                ? UiText.Format(Strings.ExpiredOn, date.ToLocalTime()) : null;
            if (expired != null && Result.IsIssuerRecognised)
                return Result.IsIssuerExpired ? UiText.Format(Strings.TheCertificateOfTheIssuerOf, certificate, expired) : $"{certificate} {expired}";
            var unknown = UiText.Format(Strings.ThisComputerDoesNotRecogniseWho, certificate);
            return expired == null || Result.IsIssuerExpired ? unknown : UiText.Format(Strings.Which, unknown, expired);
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
            var by = changes.LimitedBy != null && changes.LimitedBy != Signer ? Strings.AnEarlierSigner
                : Result.State == SignatureVerificationState.ValidTrusted && Signer is { } name ? name : Strings.TheSigner;
            return changes.Limit == ChangeLimit.FillingAndSigning
                ? UiText.Format(Strings.AllowedOnlyFillingInAndSigning, by)
                : isLocked ? UiText.Format(Strings.AllowedNoChangesAfterSigningBut, by)
                : UiText.Format(Strings.AllowedNoChangesAfterSigningButSomethingWas, by);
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
                (false, true) => Strings.TheFileHasNotChangedSince,
                (false, false) => Strings.WhatWasSignedHasNotChanged,
                (true, true) => UiText.Format(Strings.TheFileHasNotChangedSinceSealedIt, Signer),
                (true, false) => UiText.Format(Strings.WhatSealedHasNotChanged, Signer),
            };
            var doubt = Result.State == SignatureVerificationState.ValidTrusted ? "" : UiText.Format(Strings.And, Doubt);
            var after = isSeal ? UiText.Format(Strings.AfterSealedIt, Signer) : Strings.AfterThisSignature;
            var sentence = Finding switch
            {
                SignatureFinding.Confirmed or SignatureFinding.FilledInAsAllowed or SignatureFinding.FilledInUnasked
                    when isSeal => $"{intact}.",
                // An earlier signer's part is intact, but the file has the later signatures in it too.
                SignatureFinding.Confirmed or SignatureFinding.FilledInAsAllowed or SignatureFinding.FilledInUnasked
                    when !Result.CoversWholeDocument => Strings.WhatWasSignedHasNotChanged2,
                SignatureFinding.Confirmed => Strings.NotChangedSinceSigning,
                SignatureFinding.CertificateExpired or SignatureFinding.CertificateCancelled
                    or SignatureFinding.SignerNotConfirmed or SignatureFinding.NotForSigning =>
                    UiText.Format(Strings.But, intact, Doubt),
                SignatureFinding.SignedThoughLocked => $"{intact}{doubt}.",
                SignatureFinding.BoxAddedByNext =>
                    UiText.Format(Strings.TheNextSignerAddedASignature, after, doubt),
                SignatureFinding.AnswerChangedByNext => $"{intact}{doubt}.",
                SignatureFinding.AddedToBeforeNext =>
                    UiText.Format(Strings.SomethingWasAddedToTheFile, after, doubt),
                SignatureFinding.AddedTo => UiText.Format(Strings.SomethingWasAddedToTheFile2, after, doubt),
                SignatureFinding.DoesNotMatch =>
                    Signer == null ? Strings.TheFileChangedAfterItWas
                    : UiText.Format(Strings.TheFileChangedAfterSignedIt, Signer),
                _ => UiText.Format(Strings.ExciseCouldNotCheckIt, Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(Result.StatusMessage).TrimEnd('.')),
            };
            return string.Join(' ', new[] { sentence, isSeal ? Strings.TheSealDoesNotShowWho : "", BrokenLimit, Answers(changed: false, Result.BeforeNext.FilledIn),
                Answers(changed: true, Result.BeforeNext.ChangedAnswers) }.Where(s => s.Length > 0));
        }
    }

    private const int NamesShown = 5;

    private static string Answers(bool changed, IReadOnlyList<string> fields)
    {
        if (fields.Count == 0)
            return "";
        var names = string.Join(", ", fields.Take(NamesShown).Select(Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay));
        if (fields.Count > NamesShown)
            names = UiText.Format(Strings.AndMore, names, fields.Count - NamesShown);
        return changed ? UiText.Format(Strings.TheNextSignerChanged, names) : UiText.Format(Strings.TheNextSignerFilledIn, names);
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
            return (NoticeSeverity.Informational, Strings.NoCertificateSignatures, Strings.NobodySignedThisFileWithA);

        var people = signatures.Where(s => !s.Result.IsTimestamp).ToList();
        var worst = signatures.MaxBy(s => s.Finding)!;
        if (people.Count == 0 && worst.Finding == SignatureFinding.Confirmed)
            return (NoticeSeverity.Success, Strings.DatedByATimestampService, worst.Sentence);
        var isOne = people.Count <= 1;
        var signedBy = SignatureText.SignedBy(
            people.Where(s => s.Result.SealedBy == null).Select(s => s.Signer ?? Strings.Someone).ToList(),
            people.Select(s => s.Result.SealedBy).OfType<string>().ToList());
        var isOnlySealed = people.Count > 0 && people.All(s => s.Result.SealedBy != null);
        return worst.Finding switch
        {
            SignatureFinding.DoesNotMatch =>
                (NoticeSeverity.Error, isOne ? Strings.SignatureDoesNotMatch : Strings.ASignatureDoesNotMatch, worst.Sentence),
            SignatureFinding.CouldNotCheck =>
                (NoticeSeverity.Warning, isOne ? Strings.SignatureCouldNotBeChecked : Strings.ASignatureCouldNotBeChecked, worst.Sentence),
            // A name is only given as a fact when the certificate is recognised.
            SignatureFinding.AddedTo =>
                (NoticeSeverity.Warning,
                    signatures.Any(s => s.Finding == SignatureFinding.SignerNotConfirmed || s.Result.State != SignatureVerificationState.ValidTrusted)
                        ? Strings.SignedThenAddedTo : UiText.Format(Strings.ThenAddedTo, signedBy),
                    worst.Sentence),
            SignatureFinding.AddedToBeforeNext =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? UiText.Format(Strings.AddedToInBetween, signedBy) : Strings.SignedAddedToInBetween,
                    BetweenSignatures(signatures, worst, (first, next) =>
                        UiText.Format(Strings.SignedAnEarlierVersionTheFile, first, next, worst.BrokenLimit).TrimEnd())),
            SignatureFinding.SignedThoughLocked =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? UiText.Format(Strings.AfterTheFileWasLocked, signedBy) : Strings.SignedAgainAfterTheFileWas,
                    worst.Sentence),
            SignatureFinding.AnswerChangedByNext =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? UiText.Format(Strings.WithAChangedAnswer, signedBy) : Strings.SignedWithAChangedAnswer,
                    BetweenSignatures(signatures, worst, (first, next) =>
                        UiText.Plural(nameof(Strings.ChangedAnswersThatWereThereWhen_Other), worst.Result.BeforeNext.ChangedAnswers.Count, next, first))),
            SignatureFinding.FilledInUnasked =>
                (NoticeSeverity.Informational, signedBy, BetweenSignatures(signatures, worst, (first, next) =>
                    UiText.Plural(nameof(Strings.FilledInFieldsAfterSignedS_Other), worst.Result.BeforeNext.FilledIn.Count, next, first))),
            SignatureFinding.FilledInAsAllowed =>
                (NoticeSeverity.Success, signedBy, BetweenSignatures(signatures, worst, (_, next) =>
                    UiText.Plural(nameof(Strings.FilledInFieldsBeforeSigningAs_Other), worst.Result.BeforeNext.FilledIn.Count, next))),
            SignatureFinding.BoxAddedByNext =>
                (NoticeSeverity.Warning,
                    IsEveryoneConfirmed(signatures) ? signedBy : Strings.SignedNotEverySignerConfirmed,
                    BetweenSignatures(signatures, worst, (first, next) =>
                        UiText.Format(Strings.SSignatureBoxWasAddedAfter, next, first))),
            SignatureFinding.CertificateExpired or SignatureFinding.CertificateCancelled =>
                (NoticeSeverity.Warning,
                    (isOnlySealed, worst.Finding == SignatureFinding.CertificateExpired) switch
                    {
                        (true, true) => UiText.Format(Strings.CertificateExpired, signedBy),
                        (true, false) => UiText.Format(Strings.CertificateCancelled, signedBy),
                        (false, true) => Strings.SignedCertificateExpired,
                        _ => Strings.SignedCertificateCancelled,
                    },
                    isOne ? worst.Sentence : UiText.Format(Strings.TheFileHasNotChangedSinceTheLast, worst.Doubt)),
            SignatureFinding.NotForSigning when !isOne =>
                (NoticeSeverity.Warning, Strings.SignedNotEverySignerConfirmed,
                    UiText.Format(Strings.TheFileHasNotChangedSinceTheLast, worst.Doubt)),
            SignatureFinding.SignerNotConfirmed or SignatureFinding.NotForSigning =>
                (NoticeSeverity.Warning, isOne ? Strings.SignedSignerNotConfirmed : Strings.SignedNotEverySignerConfirmed,
                    isOne ? worst.Sentence
                        : Strings.TheFileHasNotChangedSinceTheLastSignatureButThis),
            _ => (NoticeSeverity.Success, signedBy, isOne || !signatures[^1].Result.CoversWholeDocument ? worst.Sentence : LastCoversAll),
        };
    }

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

    private static string LastCoversAll => Strings.TheLastSignatureCoversTheWhole;
}
