using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Xunit;
using TextAlignment = Excise.Core.Graphics.TextAlignment;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="TypewriterStyleInspector"/> against a fake host (#2150): clamping, the hex colour
/// parameter, and which changes reach the box as an undoable edit. The end-to-end inspector
/// workflow through the main view-model is in <c>TypewriterWorkflowTests</c>.
/// </summary>
public sealed class TypewriterStyleInspectorTests
{
    private sealed class FakeHost : ITypewriterStyleHost
    {
        public bool IsTypewriterMode { get; set; } = true;
        public ObservableCollection<PdfTypewriterTextOperation> TypewriterTextOperations { get; } = new();
        public List<string> RecordedEdits { get; } = new();
        public int Refreshes { get; private set; }

        public int IndexOfTypewriterOperation(Guid operationId)
        {
            for (var i = 0; i < TypewriterTextOperations.Count; i++)
                if (TypewriterTextOperations[i].Id == operationId)
                    return i;
            return -1;
        }

        public void RecordTypewriterEdit(string description, Action mutate)
        {
            RecordedEdits.Add(description);
            mutate();
        }

        public void RefreshTypewriterEditState() => Refreshes++;
    }

    private static PdfTypewriterTextOperation AddBox(FakeHost host, PdfTypewriterTextStyle style)
    {
        var box = PdfTypewriterTextOperation.Create(1, new PdfRectangle(100, 400, 400, 430), "text", style);
        host.TypewriterTextOperations.Add(box);
        return box;
    }

    [Fact]
    public void FontSizeAndAlignment_AreClampedToTheInspectorRange()
    {
        var inspector = new TypewriterStyleInspector(new FakeHost());

        inspector.TypewriterFontSize = 1;
        inspector.TypewriterFontSize.Should().Be(4);
        inspector.TypewriterFontSize = 500;
        inspector.TypewriterFontSize.Should().Be(96);

        inspector.TypewriterAlignmentIndex = -3;
        inspector.TypewriterAlignmentIndex.Should().Be(0);
        inspector.TypewriterAlignmentIndex = 9;
        inspector.TypewriterAlignmentIndex.Should().Be(2);
    }

    [Fact]
    public void SetTypewriterColor_ParsesHex_AndIgnoresBlankOrInvalid()
    {
        var inspector = new TypewriterStyleInspector(new FakeHost());

        inspector.SetTypewriterColor("#D0021B");
        inspector.TypewriterColor.Should().Be(ArgbColor.FromRgb(0xD0, 0x02, 0x1B));

        inspector.SetTypewriterColor("   ");
        inspector.SetTypewriterColor("not-a-colour");
        inspector.TypewriterColor.Should().Be(ArgbColor.FromRgb(0xD0, 0x02, 0x1B));
    }

    [Fact]
    public void Visibility_NeedsTheModeAndAnActiveBox()
    {
        var host = new FakeHost { IsTypewriterMode = true };
        var inspector = new TypewriterStyleInspector(host);
        inspector.IsTypewriterStyleInspectorVisible.Should().BeFalse("no active box");

        var box = AddBox(host, PdfTypewriterTextStyle.Default);
        inspector.SetActiveTypewriterOperation(box.Id);
        inspector.IsTypewriterStyleInspectorVisible.Should().BeTrue();

        host.IsTypewriterMode = false;
        inspector.IsTypewriterStyleInspectorVisible.Should().BeFalse("out of the mode");

        host.IsTypewriterMode = true;
        inspector.ClearActiveTypewriterOperation();
        inspector.IsTypewriterStyleInspectorVisible.Should().BeFalse("box cleared");
    }

    [Fact]
    public void ActivatingABox_PullsItsStyle_WithoutRecordingAnEdit()
    {
        var host = new FakeHost();
        var inspector = new TypewriterStyleInspector(host);
        var box = AddBox(host, new PdfTypewriterTextStyle(
            fontSize: 30, color: new PdfColor(1, 0, 0), alignment: TextAlignment.Right));

        inspector.SetActiveTypewriterOperation(box.Id);

        inspector.TypewriterFontSize.Should().Be(30);
        inspector.TypewriterColor.Should().Be(ArgbColor.FromRgb(255, 0, 0));
        inspector.TypewriterAlignmentIndex.Should().Be(2);
        host.RecordedEdits.Should().BeEmpty("syncing the inspector from the box must not write the style back");
    }

    [Fact]
    public void ChangingAValue_RestylesTheActiveBox_AsOneUndoableEdit()
    {
        var host = new FakeHost();
        var inspector = new TypewriterStyleInspector(host);
        var box = AddBox(host, PdfTypewriterTextStyle.Default);
        inspector.SetActiveTypewriterOperation(box.Id);

        inspector.TypewriterFontSize = 20;

        host.RecordedEdits.Should().Equal("Change text style");
        host.Refreshes.Should().Be(1);
        host.TypewriterTextOperations[0].Style.FontSize.Should().Be(20);
    }

    [Fact]
    public void ChangingAValue_WithNoActiveBox_RecordsNothing()
    {
        var host = new FakeHost();
        var inspector = new TypewriterStyleInspector(host);
        AddBox(host, PdfTypewriterTextStyle.Default);

        inspector.TypewriterFontSize = 20;

        host.RecordedEdits.Should().BeEmpty();
        host.TypewriterTextOperations[0].Style.FontSize.Should().Be(PdfTypewriterTextStyle.Default.FontSize);
    }

    [Fact]
    public void BuildInspectorStyle_KeepsTheBoxsFontAndLineSpacing()
    {
        var inspector = new TypewriterStyleInspector(new FakeHost());
        inspector.TypewriterFontSize = 18;
        inspector.SetTypewriterColor("#0000FF");
        inspector.TypewriterAlignmentIndex = 1;

        var style = inspector.BuildInspectorStyle(new PdfTypewriterTextStyle(fontName: "Courier", lineSpacing: 2));

        style.FontName.Should().Be("Courier");
        style.LineSpacing.Should().Be(2);
        style.FontSize.Should().Be(18);
        style.Color.Should().Be(new PdfColor(0, 0, 1));
        style.Alignment.Should().Be(TextAlignment.Center);
    }
}
