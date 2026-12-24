using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>A step that fails is neither lost nor counted as done.</summary>
public sealed class EditHistoryServiceTests
{
    [Fact]
    public async Task AFailedUndo_StaysTheNextOneToUndo()
    {
        var history = new EditHistoryService();
        var fails = true;
        history.Push("first", () => { }, () => { });
        history.Push("second", () => { if (fails) throw new InvalidOperationException("no"); }, () => { });

        await history.Invoking(h => h.UndoAsync()).Should().ThrowAsync<InvalidOperationException>();
        history.UndoDescription.Should().Be("second");
        history.CanRedo.Should().BeFalse();

        fails = false;
        await history.UndoAsync();
        history.UndoDescription.Should().Be("first");
        history.RedoDescription.Should().Be("second");
    }

    [Fact]
    public async Task AFailedRedo_StaysTheNextOneToRedo()
    {
        var history = new EditHistoryService();
        history.Push("step", () => { }, () => throw new InvalidOperationException("no"));
        await history.UndoAsync();

        await history.Invoking(h => h.RedoAsync()).Should().ThrowAsync<InvalidOperationException>();

        history.RedoDescription.Should().Be("step");
        history.CanUndo.Should().BeFalse();
    }

    [Fact]
    public async Task ASecondUndo_WhileOneRuns_DoesNothing()
    {
        var history = new EditHistoryService();
        var gate = new TaskCompletionSource();
        var undone = 0;
        history.Push("first", () => undone++, () => { });
        history.Push("second", () => { undone++; return gate.Task; }, () => Task.CompletedTask);

        var running = history.UndoAsync();
        await history.UndoAsync();
        undone.Should().Be(1);
        gate.SetResult();
        await running;

        history.UndoDescription.Should().Be("first");
    }

    [Fact]
    public async Task HistoryClearedWhileAStepRuns_StaysClear()
    {
        var history = new EditHistoryService();
        history.Push("step", () => { history.Clear(); return Task.CompletedTask; }, () => Task.CompletedTask);

        await history.UndoAsync();

        (history.CanUndo, history.CanRedo).Should().Be((false, false));
    }

    [Fact]
    public async Task Revision_MovesWithEveryStep()
    {
        var history = new EditHistoryService();
        var start = history.Revision;
        history.Push("a", () => { }, () => { });
        var pushed = history.Revision;
        await history.UndoAsync();
        history.Push("b", () => { }, () => { });

        pushed.Should().BeGreaterThan(start);
        history.Revision.Should().BeGreaterThan(pushed + 1, "one undo and one edit leave the counts as they were");
    }
}
