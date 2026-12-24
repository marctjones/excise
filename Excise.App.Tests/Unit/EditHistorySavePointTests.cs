using AwesomeAssertions;
using Excise.App.Services;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>What the undo history keeps and releases around saves (#2617).</summary>
public sealed class EditHistorySavePointTests
{
    private readonly EditHistoryService _history = new();
    private readonly List<string> _calls = [];

    private void Edit(string name, bool failUndo = false) => _history.Push(name,
        () =>
        {
            _calls.Add($"undo {name}");
            return failUndo ? throw new InvalidOperationException(name) : Task.CompletedTask;
        },
        () =>
        {
            _calls.Add($"redo {name}");
            return Task.CompletedTask;
        });

    private bool Save(string name) => _history.DocumentSaved(new SavePoint(
        () => _calls.Add($"cross {name}"), () => Task.CompletedTask, () => _calls.Add($"release {name}")));

    [Fact]
    public async Task UndoCrossesTheSaveBeforeTheEdit_AndRedoAfterIt()
    {
        Edit("a");
        Save("s").Should().BeTrue();
        await _history.UndoAsync();
        await _history.RedoAsync();
        _calls.Should().Equal("cross s", "undo a", "redo a", "cross s");
    }

    [Fact]
    public void ASaveWithNoNewEdit_IsNotKept()
    {
        Save("first").Should().BeFalse("there is nothing to undo");
        Edit("a");
        Save("second").Should().BeTrue();
        Save("third").Should().BeFalse("the second already goes back past both");
    }

    [Fact]
    public async Task ANewEdit_ReleasesTheSaveThatRedoHeld()
    {
        Edit("a");
        Save("s");
        await _history.UndoAsync();
        Edit("b");
        _calls.Should().EndWith("release s");
    }

    [Fact]
    public void OnlyTheLastFewSavesAreKept_AndClearReleasesThem()
    {
        for (var i = 0; i <= EditHistoryService.MaxSavePoints; i++)
        {
            Edit($"{i}");
            Save($"{i}");
        }
        _calls.Should().Equal("release 0");
        _history.Clear();
        _calls.Should().HaveCount(EditHistoryService.MaxSavePoints + 1);
    }

    [Fact]
    public async Task ASaveWhileAStepRuns_ClearsTheHistory()
    {
        var gate = new TaskCompletionSource();
        _history.Push("a", () => gate.Task, () => Task.CompletedTask);
        var running = _history.UndoAsync();
        Save("s").Should().BeFalse("the step belongs to neither side of the save");
        gate.SetResult();
        await running;
        (_history.CanUndo, _history.CanRedo).Should().Be((false, false));
    }

    [Fact]
    public async Task AnUndoThatFails_CrossesBack_AndStaysUndoable()
    {
        Edit("a", failUndo: true);
        Save("s");
        await FluentActions.Awaiting(_history.UndoAsync).Should().ThrowAsync<InvalidOperationException>();
        _calls.Should().Equal("cross s", "undo a", "cross s");
        _history.UndoDescription.Should().Be("a");
        _history.CanRedo.Should().BeFalse();
    }
}
