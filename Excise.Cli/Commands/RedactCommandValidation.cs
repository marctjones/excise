using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// Flag checks for <c>excise redact</c> before the shared workflow runs.
/// Console presentation of a finished run is <see cref="RedactCommandPresentation"/>.
/// </summary>
internal static class RedactCommandValidation
{
    internal readonly record struct Parsed(
        FileInfo Input,
        FileInfo Output,
        string Text,
        bool CloseWidth,
        bool DrawBox,
        (double R, double G, double B)? BoxColor,
        Excise.Core.Redaction.CarrierScrubPolicy? CarrierPolicy,
        bool OvershootBox,
        bool FixedMarker,
        bool KeepAttachments,
        Excise.Core.Redaction.RedactionProfile Profile,
        bool QuantizeGap,
        bool PreserveLayout);

    internal static bool TryValidate(ParseResult parseResult, RedactCommandOptions options, out Parsed parsed)
    {
        parsed = default;
        var input = parseResult.GetValue(options.Input)!;
        var output = parseResult.GetValue(options.Output)!;
        var text = parseResult.GetValue(options.Text)!;
        var noBox = parseResult.GetValue(options.NoBox);
        var boxColorSpec = parseResult.GetValue(options.BoxColor);
        var closeWidth = parseResult.GetValue(options.CloseWidth);
        var overshootBox = parseResult.GetValue(options.OvershootBox);
        var fixedMarker = parseResult.GetValue(options.FixedMarker);
        var quantizeGap = parseResult.GetValue(options.QuantizeGap);
        var preserveLayout = parseResult.GetValue(options.PreserveLayout);

        if (!input.Exists)
        {
            Console.Error.WriteLine($"File not found: {input.FullName}");
            return false;
        }

        if (string.IsNullOrEmpty(text))
        {
            Console.Error.WriteLine("Redaction text must not be empty.");
            return false;
        }

        if (overshootBox && closeWidth)
        {
            Console.Error.WriteLine(
                "--overshoot-box and --close-width are mutually exclusive: --close-width " +
                "removes the advance and draws no box, so there is no box width to obscure.");
            return false;
        }

        if ((fixedMarker ? 1 : 0) + (quantizeGap ? 1 : 0) + (preserveLayout ? 1 : 0) +
            (closeWidth || overshootBox ? 1 : 0) > 1)
        {
            Console.Error.WriteLine(
                "--fixed-marker, --quantize-gap, --preserve-layout, --close-width and --overshoot-box " +
                "are mutually exclusive width policies.");
            return false;
        }

        if (overshootBox && noBox)
        {
            Console.Error.WriteLine(
                "--overshoot-box and --no-box are mutually exclusive: there is no box to widen.");
            return false;
        }

        if (noBox && boxColorSpec != null)
        {
            Console.Error.WriteLine(
                "--no-box and --box-color are mutually exclusive: --no-box draws no box to colour.");
            return false;
        }

        if ((closeWidth || quantizeGap) && boxColorSpec != null)
        {
            Console.Error.WriteLine(
                $"--box-color can't be used with {(closeWidth ? "--close-width" : "--quantize-gap")}, which draws no box to colour.");
            return false;
        }

        var keepAttachments = parseResult.GetValue(options.KeepAttachments);
        var profileName = parseResult.GetValue(options.Profile) ?? "standard";
        var profile = profileName == "maximum"
            ? Excise.Core.Redaction.RedactionProfile.Maximum
            : Excise.Core.Redaction.RedactionProfile.Standard;

        var carrierPolicySpecs = parseResult.GetValue(options.CarrierPolicy) ?? Array.Empty<string>();
        if (!RedactCommand.TryParseCarrierPolicy(
                carrierPolicySpecs, out var parsedCarrierPolicy, out var policyError,
                Excise.Core.Redaction.RedactionOptions.ForProfile(profile).CarrierPolicy))
        {
            Console.Error.WriteLine($"Invalid --carrier-policy: {policyError}");
            return false;
        }
        var removals = Excise.Core.Redaction.RedactionOptions.ForProfile(profile) with { KeepAttachments = keepAttachments };
        if (RedactCommand.ReportOnlyWithoutEffect(carrierPolicySpecs, removals) is { } noEffect)
        {
            Console.Error.WriteLine($"Invalid --carrier-policy: {noEffect}.");
            return false;
        }
        Excise.Core.Redaction.CarrierScrubPolicy? carrierPolicy =
            carrierPolicySpecs.Any(spec => !string.IsNullOrWhiteSpace(spec)) ? parsedCarrierPolicy : null;

        (double R, double G, double B)? boxColor = null;
        if (boxColorSpec != null && !RedactCommand.TryParseBoxColor(boxColorSpec, out boxColor, out var colorError))
        {
            Console.Error.WriteLine($"Invalid --box-color '{boxColorSpec}': {colorError}");
            return false;
        }

        parsed = new Parsed(input, output, text, closeWidth, !noBox, boxColor, carrierPolicy,
            overshootBox, fixedMarker, keepAttachments, profile, quantizeGap, preserveLayout);
        return true;
    }
}
