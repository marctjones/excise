using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Content;

/// <summary>
/// Closes a page's own content off before more is drawn after it, so what is added starts from the page's own
/// coordinates. Many files (a PDF printed from Chrome, for one) leave a scale or a flip switched on at the end.
/// </summary>
internal static class PageContentIsolation
{
    /// <summary>
    /// <paramref name="operators"/> with what they leave switched on ended by a <c>q</c> … <c>Q</c> around them,
    /// or the same list when they leave nothing on. Colours and the line width are not looked at: whatever is added sets
    /// its own.
    /// </summary>
    /// <param name="always">Close it off whatever it leaves on, colours included, for an added drawing that relies
    /// on the initial ones.</param>
    internal static IReadOnlyList<ContentOperator> Isolate(IReadOnlyList<ContentOperator> operators, bool always = false)
    {
        var open = 0;
        var inText = false;
        var leftOn = new HashSet<string>();
        var strayRestores = new HashSet<int>();
        for (var i = 0; i < operators.Count; i++)
        {
            switch (operators[i].Name)
            {
                case "q": open++; break;
                case "Q" when open > 0: open--; break;
                // Readers ignore a Q that ends nothing. Inside the added pair it would end that one too early.
                case "Q": strayRestores.Add(i); break;
                case "BT": inText = true; break;
                case "ET": inText = false; break;
                case "cm" or "W" or "W*" or "gs" or "ri" or "i" or "\"" when open == 0:
                    leftOn.Add(operators[i].Name);
                    break;
                // Put back to its first value, one of these leaves nothing on.
                case "J" or "j" or "M" or "d" or "Tc" or "Tw" or "Tz" or "Tr" or "Ts" when open == 0:
                    if (IsInitial(operators[i])) leftOn.Remove(operators[i].Name);
                    else leftOn.Add(operators[i].Name);
                    break;
            }
        }
        if (operators.Count == 0 || (!always && leftOn.Count == 0 && !inText && open == 0)) return operators;

        var result = new List<ContentOperator>(operators.Count + open + 3) { ContentOperator.SaveState() };
        for (var i = 0; i < operators.Count; i++)
            if (!strayRestores.Contains(i))
                result.Add(operators[i]);
        if (inText) result.Add(new ContentOperator("ET"));
        for (var i = 0; i <= open; i++) result.Add(ContentOperator.RestoreState());
        return result;
    }

    // The initial values of ISO 32000-2 tables 51 and 102.
    private static bool IsInitial(ContentOperator op) => op.Name switch
    {
        "d" => op.Operands is [PdfArray { Count: 0 }, ..],
        "M" => Operand(op) == 10,
        "Tz" => Operand(op) == 100,
        _ => Operand(op) == 0,
    };

    private static double? Operand(ContentOperator op) =>
        op.Operands is [var value, ..] && value.TryGetNumber(out var number) ? number : null;

    /// <summary>Close the content of <paramref name="page"/> off. Content that leaves nothing on is not touched, unless <paramref name="always"/>.</summary>
    internal static void Isolate(PdfPage page, bool always = false)
    {
        var content = page.GetContentStream(trackSourceSpans: true, computeOperatorMetadata: false);
        var operators = content.Operators;   // a new wrapper each time it is read
        var isolated = Isolate(operators, always);
        if (ReferenceEquals(isolated, operators)) return;
        page.SetContentStream(new ContentStream(isolated)
        {
            SourceBytes = content.SourceBytes,
            SourceArrayBoundaries = content.SourceArrayBoundaries,
        });
    }
}
