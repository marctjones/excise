using System;
using System.Threading;
using Excise.App.Services.Host;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The one piece of work a pane has running in the background: how far it is, and stopping it. When the document
/// closes, what still runs is no longer current, and nothing it reports is shown.
/// </summary>
internal sealed class PaneWork(IUiThread uiThread) : ViewModelBase
{
    private CancellationTokenSource? _current;
    private int _percent;

    public bool IsBusy => _current != null;

    public int Percent
    {
        get => _percent;
        private set => this.RaiseAndSetIfChanged(ref _percent, value);
    }

    public CancellationTokenSource Begin()
    {
        var work = new CancellationTokenSource();
        Percent = 0;
        Set(work);
        return work;
    }

    /// <summary>The work ended, by itself or because it was stopped.</summary>
    public void End(CancellationTokenSource work)
    {
        if (IsCurrent(work))
            Set(null);
        work.Dispose();
    }

    /// <summary>Ask the running work to stop. It is busy until it has.</summary>
    public void Stop() => _current?.Cancel();

    /// <summary>The document closes: stop the work, and don't wait for it.</summary>
    public void Abandon()
    {
        Stop();
        Set(null);
    }

    public bool IsCurrent(CancellationTokenSource work) => ReferenceEquals(work, _current);

    public IProgress<int> ProgressOf(CancellationTokenSource work) => new Reporter(percent => uiThread.Post(() =>
    {
        if (IsCurrent(work))
            Percent = percent;
    }));

    private void Set(CancellationTokenSource? work)
    {
        _current = work;
        this.RaisePropertyChanged(nameof(IsBusy));
    }

    /// <summary>Tells the window when the percentage changes, not at every page of a long document.</summary>
    private sealed class Reporter(Action<int> report) : IProgress<int>
    {
        private int _last;

        public void Report(int value)
        {
            if (value == _last)
                return;
            _last = value;
            report(value);
        }
    }
}
