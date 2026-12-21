using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Excise.App.ViewModels;

namespace Excise.App.Tests.Utilities;

/// <summary>
/// Answers the app's own dialogs through <see cref="MainWindowViewModel.ShowDialogOverride"/>, as a
/// user would: set the fields, then run the dialog's Confirm or Cancel command.
/// </summary>
internal static class DialogAnswers
{
    /// <summary>
    /// Answer Insert Pages with <paramref name="position"/> and, when given, the typed
    /// <paramref name="pages"/>; null <paramref name="position"/> cancels. <paramref name="shown"/>
    /// receives the dialog.
    /// </summary>
    public static void AnswerInsertPages(
        this MainWindowViewModel vm, InsertPagesPosition? position, string? pages = null,
        Action<InsertPagesDialogViewModel>? shown = null)
    {
        vm.ShowDialogOverride = async dialog =>
        {
            var insert = (InsertPagesDialogViewModel)dialog;
            shown?.Invoke(insert);
            if (position is not { } chosen)
            {
                await insert.CancelCommand.Execute();
                return true;
            }
            insert.Position = chosen;
            if (pages != null)
                insert.PageRangeText = pages;
            await insert.ConfirmCommand.Execute();
            return true;
        };
    }

    /// <summary>Answer every dialog with <paramref name="answer"/>, typed as <typeparamref name="T"/>.</summary>
    public static void AnswerDialog<T>(this MainWindowViewModel vm, Func<T, Task> answer) where T : class
    {
        vm.ShowDialogOverride = async dialog =>
        {
            await answer((T)dialog);
            return true;
        };
    }
}
