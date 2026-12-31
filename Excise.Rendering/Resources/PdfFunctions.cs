using Excise.Core.Document;
using Excise.Objects.Primitives;
using CorePdfFunctionEvaluator = Excise.Objects.ColorSpaces.PdfFunctionEvaluator;

namespace Excise.Rendering.Resources;

internal static class PdfFunctions
{
    public static double[]? Evaluate(PdfObject? funcObj, double t) =>
        CorePdfFunctionEvaluator.Evaluate(funcObj, t);

    public static double[]? Evaluate(PdfObject? funcObj, double[] inputs) =>
        CorePdfFunctionEvaluator.Evaluate(funcObj, inputs);

    public static double[]? Evaluate(PdfObject? funcObj, double t, PdfDocument document) =>
        CorePdfFunctionEvaluator.Evaluate(funcObj, t, document.Resolve);

    public static double[]? Evaluate(PdfObject? funcObj, double[] inputs, PdfDocument document) =>
        CorePdfFunctionEvaluator.Evaluate(funcObj, inputs, document.Resolve);

    public static CorePdfFunctionEvaluator.PreparedPdfFunction Prepare(PdfObject? funcObj, PdfDocument document) =>
        CorePdfFunctionEvaluator.Prepare(funcObj, document.Resolve);

    public static long EvaluationCost(PdfObject? funcObj, PdfDocument document) =>
        CorePdfFunctionEvaluator.EvaluationCost(funcObj, document.Resolve);

    public static bool IsUsable(PdfObject? funcObj, PdfDocument document) =>
        CorePdfFunctionEvaluator.IsUsable(funcObj, document.Resolve);
}
