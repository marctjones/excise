using Excise.Core.Document;
using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Fonts;
using Excise.HiddenContent;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Unredact.Tests;

/// <summary>
/// Words blacked out in the picture of a scan, on pictures painted here: every letter is a thin upright stroke, so a
/// word is ink but never solid. One pixel is one point.
/// </summary>
public class ScanBoxFinderTests
{
    private const int Width = 400, Height = 300;
    private const double Size = 10;

    private readonly byte[] _gray = Enumerable.Repeat((byte)250, Width * Height).ToArray();
    private readonly List<ScanWord> _words = [];

    public ScanBoxFinderTests()
    {
        // Eight lines of ordinary text, 20 points apart, the first at the top.
        for (var line = 0; line < 8; line++)
        {
            double x = 20;
            foreach (var text in "The parcel was left for Margaret Holloway on Monday".Split(' '))
                x = Write(text, x, 280 - line * 20) + 4;
        }
    }

    [Fact]
    public void AWordUnderABoxInThePicture_IsFoundWithItsPlace_AndItsNeighborsAreNot()
    {
        var name = _words.Where(w => w.Text is "Margaret" or "Holloway").Take(2).ToList();
        Paint(name[0].Area.Left - 1, name[0].Area.Bottom - 1, name[1].Area.Right + 1, name[1].Area.Top + 1, 10);

        var found = Find().Should().ContainSingle().Subject;

        found.Text.Should().Be("Margaret Holloway");
        found.Area.Left.Should().Be(name[0].Area.Left);
        found.Area.Right.Should().Be(name[1].Area.Right);
        found.Box.Left.Should().BeApproximately(name[0].Area.Left - 1, 1.5);
        found.Box.Top.Should().BeApproximately(name[0].Area.Top + 1, 1.5);
    }

    [Fact]
    public void ABoxOverSeveralLines_GivesOneTextForEachLine()
    {
        Paint(0, 235, Width, 295, 10);

        Find().Select(f => f.Text).Should().Equal(Enumerable.Repeat("The parcel was left for Margaret Holloway on Monday", 3));
        Find().Select(f => f.Box).Distinct().Should().ContainSingle();
    }

    [Fact]
    public void APageWithoutBoxes_HasNothing() => Find().Should().BeEmpty();

    [Theory]
    [InlineData("ee")]
    [InlineData("HEE")]
    [InlineData("oe")]
    [InlineData("Cee")]
    public void WhatTextRecognitionReadsFromTheBlackBoxItself_IsNotAWord(string junk)
    {
        // Run after the redaction, it stretches a few letters over the whole box.
        foreach (var y in new[] { 100, 80, 60 })
        {
            Paint(50, y - 1, 170, y + 11, 10);
            _words.Add(new ScanWord(junk, new PdfRectangle(50, y, 170, y + Size)));
        }

        Find().Should().BeEmpty();
    }

    [Theory]
    [InlineData(240)] // white on black
    [InlineData(100)] // gray on black, darker than what counts as dark
    public void AHeadingThatCanBeReadInItsBlackBand_IsNotHidden(byte ink)
    {
        Paint(20, 99, 200, 111, 15);
        Write("General", 24, 100, ink);
        Write("Findings", 70, 100, ink);

        Find().Should().BeEmpty();
    }

    [Fact]
    public void TextOnADarkPhoto_IsNotHidden()
    {
        for (var y = 60; y < 120; y++)
            for (var x = 20; x < 200; x++)
                _gray[(Height - 1 - y) * Width + x] = (byte)(x / 7 % 3 * 40);
        _words.Add(new ScanWord("Harbor", WordArea("Harbor", 60, 80)));

        Find().Should().BeEmpty();
    }

    [Fact]
    public void TextThatLiesBesideItsPicture_IsMovedOntoIt()
    {
        // Seven points up: without the move, the box covers the lower line's word and not its own.
        var name = _words.Where(w => w.Text == "Margaret").ElementAt(3).Area;
        Paint(name.Left - 1, name.Bottom - 1, name.Right + 1, name.Top + 1, 10);
        for (var i = 0; i < _words.Count; i++)
        {
            var area = _words[i].Area;
            _words[i] = _words[i] with { Area = new PdfRectangle(area.Left + 2, area.Bottom + 7, area.Right + 2, area.Top + 7) };
        }

        var found = Find().Should().ContainSingle().Subject;
        found.Text.Should().Be("Margaret");
        found.Area.Bottom.Should().Be(name.Bottom + 7, "the place is where the file has the word");
    }

    [Fact]
    public void AScanStoredOnItsSide_IsReadAlongItsLines()
    {
        var upright = _words.ToList();
        var name = upright.First(w => w.Text == "Holloway").Area;
        Paint(name.Left - 1, name.Bottom - 1, name.Right + 1, name.Top + 1, 10);

        // A quarter turn to the left: x becomes y.
        var turned = new byte[_gray.Length];
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                turned[(Width - 1 - x) * Height + (Height - 1 - y)] = _gray[(Height - 1 - y) * Width + x];
        var words = upright.Select(w => new ScanWord(
            w.Text, new PdfRectangle(Height - w.Area.Top, w.Area.Left, Height - w.Area.Bottom, w.Area.Right), IsSideways: true)).ToList();

        ScanBoxFinder.Find(new ScanPicture(turned, Height, Width, 1, new PdfRectangle(0, 0, Height, Width)), words)
            .Select(f => f.Text).Should().Equal("Holloway");
    }

    private IReadOnlyList<ScanBoxText> Find() =>
        ScanBoxFinder.Find(new ScanPicture(_gray, Width, Height, 1, new PdfRectangle(0, 0, Width, Height)), _words);

    /// <summary>Adds a word to the picture and to the text, and returns where it ends.</summary>
    private double Write(string text, double left, double bottom, byte ink = 20)
    {
        var area = WordArea(text, left, bottom);
        _words.Add(new ScanWord(text, area));
        for (var x = area.Left + 1; x < area.Right; x += 4)
            Paint(x, bottom + 1, x + 1, bottom + 9, ink);
        return area.Right;
    }

    private static PdfRectangle WordArea(string text, double left, double bottom)
    {
        var width = text.Sum(c => StandardFontMetrics.TryGetWidth("Helvetica", c, out var w) ? w : 0) / 1000 * Size;
        return new PdfRectangle(left, bottom, left + width, bottom + Size);
    }

    private void Paint(double left, double bottom, double right, double top, byte gray)
    {
        for (var y = (int)Math.Round(bottom); y < Math.Min(Height, (int)Math.Round(top)); y++)
            for (var x = Math.Max(0, (int)Math.Round(left)); x < Math.Min(Width, (int)Math.Round(right)); x++)
                _gray[(Height - 1 - y) * Width + x] = gray;
    }
}
