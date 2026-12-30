namespace Excise.Xfa;

/// <summary>The buttons under a question of a form's script, by the numbers <c>messageBox</c> takes.</summary>
internal enum XfaQuestionButtons
{
    OkCancel = 1,
    YesNo = 2,
    YesNoCancel = 3,
}

/// <summary>A question a form's script puts to the person. Document text: escape it for display.</summary>
internal sealed record XfaQuestion(string Text, XfaQuestionButtons Buttons)
{
    // What messageBox answers with.
    public const int Ok = 1, Cancel = 2, No = 3, Yes = 4;

    /// <summary>The answer that agrees to nothing, for a question that is closed or can't be shown.</summary>
    public int Refusal => Buttons == XfaQuestionButtons.YesNo ? No : Cancel;
}

/// <summary>
/// Lets scripts ask the person something (#2878) without waiting for the answer while they run. A question that has no answer yet
/// ends the work with <see cref="XfaQuestionException"/>. The work is on a copy, so it is dropped, the person is
/// asked, and the same work is done again with the answer.
/// </summary>
internal sealed class XfaQuestions(IReadOnlyList<(XfaQuestion Question, int Answer)> answered)
{
    /// <summary>Questions one entry or one press may ask, so that a script can't go on asking for ever.</summary>
    internal const int Max = 10;

    private int _next;

    public int Ask(XfaQuestion question)
    {
        if (_next >= Max)
            throw new Excise.Xfa.FormCalc.FormCalcRuntimeException($"it asked more than {Max} questions.");
        if (_next == answered.Count)
            throw new XfaQuestionException(question);
        var (before, answer) = answered[_next++];
        return before == question ? answer
            : throw new Excise.Xfa.FormCalc.FormCalcRuntimeException("it did not ask the same question again.");
    }
}

/// <summary>A script needs an answer to go on.</summary>
internal sealed class XfaQuestionException(XfaQuestion question) : Exception(question.Text)
{
    public XfaQuestion Question { get; } = question;
}
