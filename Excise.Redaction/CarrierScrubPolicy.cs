using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Redaction;

/// <summary>
/// How the term scrub treats ONE document-level carrier (#1188/#1169).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why one policy is not enough.</b> Substring-stripping the term is right
/// for free-form prose and can be actively harmful for a KNOWN or STRUCTURED
/// string: redacting <c>your</c> turns
/// <c>https://www.irs.gov/your-account</c> into
/// <c>https://www.irs.gov/-account</c>, and anyone who knows the site's URL
/// scheme reads the removed word straight back out of the surrounding fixed
/// text. The residue REVEALS the secret the redaction was for (#1169).
/// </para>
/// <para>
/// Link addresses, destination names and scripts therefore default to
/// <see cref="RemoveWhole"/> (Marc's decision, 2026-12-29), and everything a
/// person reads as a sentence to <see cref="Strip"/>. Internal names inside a
/// carrier that also holds sentences (a form field's name beside its tooltip)
/// go whole under both.
/// </para>
/// </remarks>
public enum CarrierScrubMode
{
    /// <summary>
    /// Cut the matched substring out and keep the rest of the value. The
    /// default for free-form prose, for which it is correct; leaves
    /// a length/structure residue in a known string.
    /// </summary>
    Strip,

    /// <summary>
    /// Drop the ENTIRE value the term was found in — the whole <c>/URI</c>,
    /// bookmark title, metadata field — so no surrounding structure survives to
    /// infer the removed text from. Destroys more of the document than
    /// <see cref="Strip"/>, deliberately.
    /// </summary>
    RemoveWhole,

    /// <summary>
    /// Change nothing; REPORT that the carrier holds the term and let the user
    /// decide. The "surface, don't guess" half of the decided carrier policy.
    /// </summary>
    /// <remarks>
    /// ⚠️ This LEAVES THE TERM IN THE DOCUMENT. A redaction run with a
    /// report-only carrier has not finished until the human acts on the report.
    /// </remarks>
    ReportOnly,
}

/// <summary>
/// What the term scrub did to one carrier — the per-carrier half of the
/// "visible in the result" rule (#1052/#1169): a user who cannot tell which
/// policy ran cannot reason about what was left behind.
/// </summary>
/// <param name="Carrier">The single carrier flag this row is about.</param>
/// <param name="Mode">The mode that actually ran.</param>
/// <param name="TermFound">
/// True when the term was present in this carrier. Under
/// <see cref="CarrierScrubMode.ReportOnly"/> this is the whole point of the run;
/// under the other modes it says the carrier was a real hit rather than a no-op.
/// </param>
/// <param name="Modified">True when the document was actually changed.</param>
/// <param name="RefusedReason">
/// Non-null when the requested mode could NOT be honoured — the carrier is
/// reported unscrubbed rather than silently downgraded to a mode the caller did
/// not ask for.
/// </param>
public sealed record CarrierScrubResult(
    RedactionCarriers Carrier,
    CarrierScrubMode Mode,
    bool TermFound,
    bool Modified,
    string? RefusedReason = null)
{
    /// <summary>
    /// Where a link address, an internal name or a script was removed whole, one entry for each value.
    /// It never repeats the value itself, which held the redacted text.
    /// </summary>
    public IReadOnlyList<string> RemovedWhole { get; init; } = [];
}

/// <summary>
/// The result of one <c>PdfDocumentSanitizer.ScrubTerms</c> pass: whether
/// anything changed, and one row per carrier that was in scope.
/// </summary>
public sealed record CarrierScrubOutcome(
    bool Changed,
    IReadOnlyList<CarrierScrubResult> Carriers)
{
    /// <summary>Nothing in scope, nothing done.</summary>
    public static CarrierScrubOutcome Empty { get; } =
        new(false, Array.Empty<CarrierScrubResult>());

    /// <summary>The row for <paramref name="carrier"/>, or null when it was out of scope.</summary>
    public CarrierScrubResult? For(RedactionCarriers carrier) =>
        Carriers.FirstOrDefault(c => c.Carrier == carrier);

    /// <summary>
    /// Carriers that hold the term and were deliberately NOT changed
    /// (<see cref="CarrierScrubMode.ReportOnly"/>) or could not be. These are
    /// the rows a caller must show a human.
    /// </summary>
    public IReadOnlyList<CarrierScrubResult> NeedingAttention =>
        Carriers.Where(c => (c.TermFound && !c.Modified) || c.RefusedReason != null).ToList();
}

/// <summary>
/// Per-carrier scrub modes (#1188's engine surface, #1169's policy model).
/// Immutable; build one with <see cref="Default"/> / <see cref="Uniform"/> and
/// narrow it with <see cref="With"/>.
/// </summary>
/// <example>
/// <code>
/// // Leave link addresses alone and tell me about them.
/// var policy = CarrierScrubPolicy.Default
///     .With(RedactionCarriers.ActionUris, CarrierScrubMode.ReportOnly);
/// </code>
/// </example>
public sealed class CarrierScrubPolicy : IEquatable<CarrierScrubPolicy>
{
    /// <summary>Every individual carrier flag, in declaration order.</summary>
    public static readonly IReadOnlyList<RedactionCarriers> AllCarriers = new[]
    {
        RedactionCarriers.Info,
        RedactionCarriers.Xmp,
        RedactionCarriers.Xfa,
        RedactionCarriers.Outlines,
        RedactionCarriers.Annotations,
        RedactionCarriers.FormFields,
        RedactionCarriers.StructTree,
        RedactionCarriers.JavaScript,
        RedactionCarriers.EmbeddedFiles,
        RedactionCarriers.ActionUris,
        RedactionCarriers.MarkedContent,
        RedactionCarriers.PageLabels,
        RedactionCarriers.NameTreeKeys,
        RedactionCarriers.Signatures,
        RedactionCarriers.OptionalContent,
        RedactionCarriers.UnexecutedOperands,
    };

    /// <summary>The carriers whose values follow a known pattern, so a cut word can be read back from the rest.</summary>
    private const RedactionCarriers FixedSyntax =
        RedactionCarriers.ActionUris | RedactionCarriers.NameTreeKeys | RedactionCarriers.JavaScript;

    private readonly CarrierScrubMode[] _modes;

    // The carriers that remove whole values only because that is their default.
    private readonly RedactionCarriers _byDefault;

    private CarrierScrubPolicy(CarrierScrubMode[] modes, RedactionCarriers byDefault = RedactionCarriers.None)
    {
        _modes = modes;
        _byDefault = byDefault;
    }

    /// <summary>
    /// <see cref="CarrierScrubMode.RemoveWhole"/> for link addresses, destination and other name-tree names and
    /// scripts, where the rest of the value would show the word; <see cref="CarrierScrubMode.Strip"/> elsewhere.
    /// </summary>
    /// <remarks>
    /// Terms of one or two characters are left alone in all of them, as under <see cref="CarrierScrubMode.Strip"/>:
    /// "ny" is in every address with "company". Set a carrier to <see cref="CarrierScrubMode.RemoveWhole"/>
    /// yourself and short terms count too.
    /// </remarks>
    public static CarrierScrubPolicy Default { get; } =
        new(Uniform(CarrierScrubMode.Strip).With(FixedSyntax, CarrierScrubMode.RemoveWhole)._modes, FixedSyntax);

    /// <summary>The same mode on every carrier.</summary>
    public static CarrierScrubPolicy Uniform(CarrierScrubMode mode)
    {
        var modes = new CarrierScrubMode[AllCarriers.Count];
        Array.Fill(modes, mode);
        return new CarrierScrubPolicy(modes);
    }

    /// <summary>The mode for one carrier. Unknown flags read as <see cref="CarrierScrubMode.Strip"/>.</summary>
    public CarrierScrubMode ModeFor(RedactionCarriers carrier)
    {
        var index = IndexOf(carrier);
        return index < 0 ? CarrierScrubMode.Strip : _modes[index];
    }

    /// <summary>
    /// A copy with <paramref name="mode"/> applied to every flag set in
    /// <paramref name="carriers"/> (a combination is allowed).
    /// </summary>
    public CarrierScrubPolicy With(RedactionCarriers carriers, CarrierScrubMode mode)
    {
        var modes = (CarrierScrubMode[])_modes.Clone();
        for (var i = 0; i < AllCarriers.Count; i++)
            if ((carriers & AllCarriers[i]) != 0)
                modes[i] = mode;
        return new CarrierScrubPolicy(modes, _byDefault & ~carriers);
    }

    /// <summary>Whether terms under the scrub floor of three characters are acted on in <paramref name="carrier"/>.</summary>
    internal bool ActsOnShortTerms(RedactionCarriers carrier) =>
        ModeFor(carrier) == CarrierScrubMode.RemoveWhole && (_byDefault & carrier) == 0;

    /// <summary>True when every carrier uses <paramref name="mode"/>.</summary>
    public bool IsUniform(CarrierScrubMode mode) => _modes.All(m => m == mode);

    private static int IndexOf(RedactionCarriers carrier)
    {
        for (var i = 0; i < AllCarriers.Count; i++)
            if (AllCarriers[i] == carrier) return i;
        return -1;
    }

    /// <inheritdoc/>
    public bool Equals(CarrierScrubPolicy? other) =>
        other != null && _byDefault == other._byDefault && _modes.AsSpan().SequenceEqual(other._modes);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as CarrierScrubPolicy);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var mode in _modes) hash.Add(mode);
        hash.Add(_byDefault);
        return hash.ToHashCode();
    }

    /// <inheritdoc/>
    public override string ToString() =>
        IsUniform(CarrierScrubMode.Strip) ? "all Strip"
        : string.Join(", ", AllCarriers.Select((c, i) => $"{c}={_modes[i]}"));
}
