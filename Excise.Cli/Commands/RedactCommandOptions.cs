using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// The named arguments and options of <c>excise redact</c>. Building them is this type's job;
/// <see cref="RedactCommand.Create"/> only attaches them to the command.
/// </summary>
internal sealed class RedactCommandOptions
{
    internal Argument<FileInfo> Input { get; }
    internal Argument<FileInfo> Output { get; }
    internal Argument<string> Text { get; }
    internal Option<bool> CaseSensitive { get; }
    internal Option<bool> CloseWidth { get; }
    internal Option<bool> FixedMarker { get; }
    internal Option<bool> PreserveLayout { get; }
    internal Option<bool> QuantizeGap { get; }
    internal Option<string?> Password { get; }
    internal Option<bool> AllowDecrypt { get; }
    internal Option<bool> NoBox { get; }
    internal Option<string?> BoxColor { get; }
    internal Option<bool> OvershootBox { get; }
    internal Option<bool> WholeWord { get; }
    internal Option<bool> ExactSeparators { get; }
    internal Option<bool> MatchClosedCompounds { get; }
    internal Option<bool> MatchWordForms { get; }
    internal Option<bool> ExactAccents { get; }
    internal Option<string[]> CarrierPolicy { get; }
    internal Option<bool> KeepAttachments { get; }
    internal Option<string> Profile { get; }
    internal Option<bool> Progress { get; }
    internal Option<bool> Verbose { get; }

    private RedactCommandOptions(
        Argument<FileInfo> input, Argument<FileInfo> output, Argument<string> text,
        Option<bool> caseSensitive, Option<bool> closeWidth, Option<bool> fixedMarker,
        Option<bool> preserveLayout, Option<bool> quantizeGap, Option<string?> password,
        Option<bool> allowDecrypt, Option<bool> noBox, Option<string?> boxColor,
        Option<bool> overshootBox, Option<bool> wholeWord, Option<bool> exactSeparators,
        Option<bool> matchClosedCompounds, Option<bool> matchWordForms, Option<bool> exactAccents,
        Option<string[]> carrierPolicy, Option<bool> keepAttachments, Option<string> profile,
        Option<bool> progress, Option<bool> verbose)
    {
        Input = input; Output = output; Text = text;
        CaseSensitive = caseSensitive; CloseWidth = closeWidth; FixedMarker = fixedMarker;
        PreserveLayout = preserveLayout; QuantizeGap = quantizeGap; Password = password;
        AllowDecrypt = allowDecrypt; NoBox = noBox; BoxColor = boxColor;
        OvershootBox = overshootBox; WholeWord = wholeWord; ExactSeparators = exactSeparators;
        MatchClosedCompounds = matchClosedCompounds; MatchWordForms = matchWordForms;
        ExactAccents = exactAccents; CarrierPolicy = carrierPolicy; KeepAttachments = keepAttachments;
        Profile = profile; Progress = progress; Verbose = verbose;
    }

    internal static RedactCommandOptions Build()
    {
        var inputArgument = new Argument<FileInfo>("input") { Description = "Input PDF file" };
        var outputArgument = new Argument<FileInfo>("output") { Description = "Output PDF path" };
        var textArgument = new Argument<string>("text") { Description = "Text to remove (all occurrences)" };
        var (caseSensitiveOption, wholeWordOption, exactSeparatorsOption, matchClosedCompoundsOption,
            matchWordFormsOption, exactAccentsOption) = RedactCommandMatchOptions.Build();
        var (closeWidthOption, fixedMarkerOption, preserveLayoutOption, quantizeGapOption, overshootBoxOption)
            = RedactCommandWidthOptions.Build();
        var (passwordOption, allowDecryptOption, noBoxOption, boxColorOption, carrierPolicyOption,
            keepAttachmentsOption, profileOption, progressOption, verboseOption) = RedactCommandOutputOptions.Build();

        return new RedactCommandOptions(
            inputArgument, outputArgument, textArgument, caseSensitiveOption, closeWidthOption,
            fixedMarkerOption, preserveLayoutOption, quantizeGapOption, passwordOption,
            allowDecryptOption, noBoxOption, boxColorOption, overshootBoxOption, wholeWordOption,
            exactSeparatorsOption, matchClosedCompoundsOption, matchWordFormsOption, exactAccentsOption,
            carrierPolicyOption, keepAttachmentsOption, profileOption, progressOption, verboseOption);
    }

    internal void Attach(Command command)
    {
        command.Arguments.Add(Input);
        command.Arguments.Add(Output);
        command.Arguments.Add(Text);
        command.Options.Add(CaseSensitive);
        command.Options.Add(CloseWidth);
        command.Options.Add(FixedMarker);
        command.Options.Add(PreserveLayout);
        command.Options.Add(QuantizeGap);
        command.Options.Add(Password);
        command.Options.Add(AllowDecrypt);
        command.Options.Add(NoBox);
        command.Options.Add(BoxColor);
        command.Options.Add(Profile);
        command.Options.Add(OvershootBox);
        command.Options.Add(WholeWord);
        command.Options.Add(ExactSeparators);
        command.Options.Add(MatchClosedCompounds);
        command.Options.Add(ExactAccents);
        command.Options.Add(MatchWordForms);
        command.Options.Add(CarrierPolicy);
        command.Options.Add(KeepAttachments);
        command.Options.Add(Progress);
        command.Options.Add(Verbose);
    }
}
