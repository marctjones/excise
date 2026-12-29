using System;
using System.Collections.Generic;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Core.Xfa;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Changes to the open dynamic XFA form, worked out beside it (<see cref="XfaFormWork"/>, #2754), so that the
/// form's scripts never hold up the window. One at a time, in the order they were made: a change made while
/// another runs waits for it, because it starts from what that one's scripts leave.
/// </summary>
internal sealed class XfaFormRuns : ViewModelBase
{
    /// <summary>How long a change takes before the window says so, with a way to stop its scripts.</summary>
    internal static readonly TimeSpan NoticeDelay = TimeSpan.FromSeconds(1);

    private Task _last = Task.CompletedTask;
    private CancellationTokenSource? _scripts;
    private CancellationTokenSource? _work;
    private int _documents;
    private bool _isNoticeOpen;
    private int _pending;

    public XfaFormRuns() => StopCommand = ReactiveCommand.Create(() => _scripts?.Cancel());

    /// <summary>End the scripts that run now: what the person entered is kept, what the scripts did is not.</summary>
    public ReactiveCommand<Unit, Unit> StopCommand { get; }

    /// <summary>
    /// Shows the person a question a script asks, and answers with their choice (<see cref="XfaQuestion"/>'s numbers).
    /// The script does not wait: its work is dropped, and done again with the answer.
    /// </summary>
    public Func<XfaQuestion, Task<int>>? Ask { get; set; }

    /// <summary>Scripts have been running for a while.</summary>
    public bool IsNoticeOpen
    {
        get => _isNoticeOpen;
        private set => this.RaiseAndSetIfChanged(ref _isNoticeOpen, value);
    }

    /// <summary>A change is not in the document yet.</summary>
    public bool IsBusy => _pending > 0;

    /// <summary>Done when every change made so far is in the document, or was refused. Never fails.</summary>
    public async Task SettledAsync()
    {
        while (IsBusy)
            await _last;
    }

    /// <summary>The document is going away: drop what is not in it yet.</summary>
    public void Close()
    {
        _documents++;
        _work?.Cancel();
    }

    /// <summary>
    /// Make a change. <paramref name="start"/> copies the form when its turn comes. Throws what the form refuses it
    /// with, and <see cref="OperationCanceledException"/> when the document was closed first.
    /// </summary>
    /// <param name="applied">Told of the change as soon as it is in the document, before the next one starts.</param>
    public Task RunAsync(Func<XfaFormWork> start, Func<XfaFillChange, Task> applied)
    {
        var before = _last;
        _pending++;
        var run = RunAfterAsync(before, start, applied, _documents);
        _last = Quietly(run);
        return run;

        static async Task Quietly(Task run) =>
            await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
    }

    /// <summary>For a change that waits its turn: whether another comes after it, which will draw the pages for both.</summary>
    public bool MoreWaiting => _pending > 1;

    private async Task RunAfterAsync(Task before, Func<XfaFormWork> start, Func<XfaFillChange, Task> applied, int document)
    {
        try
        {
            await before;
            // Twice at most: something else that changed the form's data meanwhile is one moment, not a habit.
            var answers = new List<(XfaQuestion, int)>();
            for (var attempt = 1; ; attempt++)
            {
                ThrowIfClosed();
                var work = start();
                work.Answers = Ask == null ? null : answers;
                await WorkAsync(work);
                ThrowIfClosed();
                if (work.Question is { } question)
                {
                    answers.Add((question, await Ask!(question)));
                    attempt--;
                    continue;
                }
                if (work.Apply() is { } change)
                {
                    await applied(change);
                    return;
                }
                if (attempt == 2)
                    throw new InvalidOperationException("the form changed while it was being updated.");
            }
        }
        finally
        {
            _pending--;
        }

        void ThrowIfClosed()
        {
            if (document != _documents)
                throw new OperationCanceledException("The document was closed.");
        }
    }

    private async Task WorkAsync(XfaFormWork work)
    {
        using var scripts = new CancellationTokenSource();
        using var closing = new CancellationTokenSource();
        _scripts = scripts;
        _work = closing;
        try
        {
            var running = Task.Run(() => work.Run(scripts.Token, closing.Token), CancellationToken.None);
            if (await Task.WhenAny(running, Task.Delay(NoticeDelay, CancellationToken.None)) != running)
                IsNoticeOpen = true;
            await running;
        }
        finally
        {
            _scripts = null;
            _work = null;
            IsNoticeOpen = false;
        }
    }
}
