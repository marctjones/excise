using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The page color that text read from under a box must stand out from. Here, because it needs real bitmaps.</summary>
[Collection("AvaloniaTests")]
public sealed class ReadTextPageColorTests
{
    [FixedAvaloniaFact]
    public void TheColorAround_IsThePages_NotTheBoxes()
    {
        // A green page of 100 by 60 with a black box; half of it is drawn, at two pixels per DIP.
        var box = new Rect(20, 20, 40, 10);
        using var drawn = new WriteableBitmap(new PixelSize(200, 60), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var pixels = drawn.Lock())
            for (var y = 0; y < 60; y++)
            for (var x = 0; x < 200; x++)
                Marshal.WriteInt32(pixels.Address + y * pixels.RowBytes + x * 4,
                    unchecked((int)(box.Contains(new Point(x / 2.0, 15 + y / 2.0)) ? 0xFF000000 : 0xFF2E9E4F)));

        ReadTextColors.Around(drawn, new Rect(0, 15, 100, 30), box).Should().Be(Color.Parse("#2E9E4F"));
        ReadTextColors.Around(drawn, new Rect(0, 200, 100, 30), box).Should().Be(Colors.White, "nothing is drawn there yet");
        ReadTextColors.Around(null, default, box).Should().Be(Colors.White);
    }
}
