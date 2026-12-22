namespace Excise.App.Models;

/// <summary>How serious an in-window notice is (#2150); <see cref="Controls.NoticeBar"/> shows it.</summary>
internal enum NoticeSeverity
{
    Informational,
    Success,
    Warning,
    Error,
}
