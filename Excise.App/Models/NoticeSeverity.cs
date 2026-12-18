namespace Excise.App.Models;

/// <summary>
/// How serious an in-window notice is (#2150). The view maps it to the info bar's own severity
/// with <see cref="Converters.NoticeSeverityToInfoBarConverter"/>.
/// </summary>
internal enum NoticeSeverity
{
    Informational,
    Warning,
}
