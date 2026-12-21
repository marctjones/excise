using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Redaction;

namespace Excise.Cli.Commands;

internal static class AuditInspectionHandler
{
    internal static AuditInspectionResult Execute(
        AuditInspectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        cancellationToken.ThrowIfCancellationRequested();

        var file = new FileInfo(request.FilePath);
        if (!file.Exists)
            throw new FileNotFoundException("The PDF input file does not exist.", file.FullName);

        using var document = string.IsNullOrEmpty(request.Password)
            ? PdfDocument.Open(file.FullName)
            : PdfDocument.Open(file.FullName, new PdfOpenOptions { UserPassword = request.Password });
        var structuralHits = HiddenTextDetector.Scan(
            document,
            includeVisibleFailedRedactions: true);
        cancellationToken.ThrowIfCancellationRequested();

        return new AuditInspectionResult(
            file.FullName, structuralHits, ImageTextCoverage.MayHoldImageText(document));
    }
}

internal readonly record struct AuditInspectionRequest(
    string FilePath,
    string? Password);

internal sealed record AuditInspectionResult(
    string FilePath,
    IReadOnlyList<HiddenTextRecord> StructuralHits,
    bool ImageTextNotChecked)
{
    internal int TotalHitCount => StructuralHits.Count;
}
