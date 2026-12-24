using System.Collections.Generic;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Excise.Core.Encryption;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="AnnotationToolModes"/> against a fake host (#2150): the /P gate guards arming but
/// not disarming, picking another kind re-selects rather than leaving the tool, and the armed
/// kind and the window's mode text are raised in the order the old partial raised them. Arming
/// through the real window is pinned by <c>OptionalToolbarTests</c> and the tool
/// placement tests.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class AnnotationToolModesTests
{
    private sealed class FakeHost(List<string> log) : IAnnotationToolHost
    {
        public ActiveTool ActiveTool { get; private set; }
        public bool Permit { get; set; } = true;
        public List<DocumentAction> PermissionAsks { get; } = new();

        public void SetTool(ActiveTool tool, bool on)
        {
            if (on)
                SetActiveTool(tool);
            else if (ActiveTool == tool)
                SetActiveTool(ActiveTool.None);
        }

        public void SetActiveTool(ActiveTool tool)
        {
            log.Add($"tool:{tool}");
            ActiveTool = tool;
        }

        public bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
        {
            PermissionAsks.Add(action);
            return Permit;
        }

        public void FinishDrawing() => log.Add("finish-drawing");

        public void RaiseArmedToolChanged() => log.Add("armed");
    }

    private static (AnnotationToolModes Tools, FakeHost Host, List<string> Log) Create()
    {
        var log = new List<string>();
        var host = new FakeHost(log);
        var tools = new AnnotationToolModes(host);
        tools.PropertyChanged += (_, e) => log.Add(e.PropertyName!);
        return (tools, host, log);
    }

    [FixedAvaloniaFact]
    public void ArmingAPathKind_IsRefusedByTheGate_AndLeavesTheToolAlone()
    {
        var (tools, host, log) = Create();
        host.Permit = false;

        tools.TogglePathMode(PathAnnotationKind.Arrow);

        host.PermissionAsks.Should().Equal(DocumentAction.Annotate);
        host.ActiveTool.Should().Be(ActiveTool.None);
        tools.PathAnnotationKind.Should().Be(PathAnnotationKind.Ink);
        log.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public void PickingAnotherPathKind_SelectsIt_AndPickingItAgainDisarms_WithoutAskingTheGate()
    {
        var (tools, host, _) = Create();

        tools.TogglePathMode(PathAnnotationKind.Line);
        tools.TogglePathMode(PathAnnotationKind.Arrow);

        host.ActiveTool.Should().Be(ActiveTool.PathAnnotation);
        tools.PathAnnotationKind.Should().Be(PathAnnotationKind.Arrow);
        tools.PathCaptureKind.Should().Be(PathCaptureKind.Segment);

        host.Permit = false;
        tools.TogglePathMode(PathAnnotationKind.Arrow);

        host.ActiveTool.Should().Be(ActiveTool.None);
        host.PermissionAsks.Should().HaveCount(2, "leaving a tool is never gated");
    }

    [FixedAvaloniaFact]
    public void AKindChange_FinishesTheDrawing_ThenRaisesTheKind_ThenTheCaptureKind_ThenTheWindowsModeText()
    {
        var (tools, _, log) = Create();

        tools.PathAnnotationKind = PathAnnotationKind.Polygon;

        log.Should().Equal(
            "finish-drawing",
            nameof(AnnotationToolModes.PathAnnotationKind),
            nameof(AnnotationToolModes.PathCaptureKind),
            "armed");
    }

    [FixedAvaloniaFact]
    public void AStamp_IsStagedWithItsName_AndADifferentStampNameReSelectsInsteadOfDisarming()
    {
        var (tools, host, _) = Create();

        tools.ToggleShapeMode(ShapeAnnotationKind.Stamp, "Approved");
        tools.StagedStampName.Should().Be("Approved");

        tools.ToggleShapeMode(ShapeAnnotationKind.Stamp, "Draft");
        host.ActiveTool.Should().Be(ActiveTool.ShapeAnnotation);
        tools.StagedStampName.Should().Be("Draft");

        tools.ToggleShapeMode(ShapeAnnotationKind.Square);
        tools.StagedStampName.Should().BeNull("only a stamp carries a name");
    }

    [FixedAvaloniaFact]
    public void ArmingMarkup_MakesTextSelectionTheTool_AndDroppingItRaisesOnlyTheFlag()
    {
        var (tools, host, log) = Create();

        tools.ToggleMarkupMode(MarkupAnnotationKind.Underline);

        host.ActiveTool.Should().Be(ActiveTool.TextSelection);
        tools.IsMarkupAnnotationMode.Should().BeTrue();
        tools.MarkupAnnotationKind.Should().Be(MarkupAnnotationKind.Underline);

        log.Clear();
        tools.DropMarkupArming();
        tools.DropMarkupArming();

        tools.IsMarkupAnnotationMode.Should().BeFalse();
        log.Should().Equal(nameof(AnnotationToolModes.IsMarkupAnnotationMode));
    }

    [FixedAvaloniaFact]
    public void TheStickyNoteTool_IsGatedOnEntry_ButLeavesFreely()
    {
        var (tools, host, _) = Create();

        tools.IsStickyNoteToolActive = true;
        host.ActiveTool.Should().Be(ActiveTool.StickyNote);

        host.Permit = false;
        tools.IsStickyNoteToolActive = false;
        host.ActiveTool.Should().Be(ActiveTool.None);
        host.PermissionAsks.Should().Equal(DocumentAction.Annotate);
    }
}
