using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AwesomeAssertions;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;
using Excise.Core.Document;

namespace Excise.App.Tests.UI;

/// <summary>
/// The thumbnail session makes and frees sidebar images only through the host's
/// <see cref="IThumbnailImageFactory"/> (#2436): every image it publishes came from
/// <see cref="IThumbnailImageFactory.Create"/>, and every one it drops goes back through
/// <see cref="IThumbnailImageFactory.Release"/>, whether evicted or reset.
/// </summary>
[Collection("AvaloniaTests")]
public class ThumbnailImageFactoryTests
{
    [Fact(Timeout = 120_000)]
    public async Task Session_PublishesFactoryImages_AndReleasesEachOnEvictAndReset()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-thumb-factory-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var factory = new RecordingFactory();
        using var session = new ThumbnailSidebarSession(NullLogger.Instance, new InlineUiThread(), factory)
        {
            PrewarmEnabled = false,
        };
        try
        {
            var document = PdfCoreDocument.Open(File.ReadAllBytes(path));
            session.Start(path, document, document.PageCount,
                cacheSalt: "thumb-factory-" + Guid.NewGuid().ToString("N"));

            await session.EnsureLoadedAsync(0);
            await session.EnsureLoadedAsync(1);

            factory.Created.Should().HaveCount(2, "one image per loaded page");
            session.Items[0].ThumbnailImage.Should().BeSameAs(factory.Created[0]);
            session.Items[1].ThumbnailImage.Should().BeSameAs(factory.Created[1]);
            factory.Released.Should().BeEmpty();

            // Nothing is visible, so a trim evicts every loaded page.
            session.TrimToVisible(0);
            session.Items[0].ThumbnailImage.Should().BeNull();
            factory.Released.Should().BeEquivalentTo(factory.Created, "an evicted image goes back to the host");

            await session.EnsureLoadedAsync(2);
            session.Reset();
            factory.Released.Should().HaveCount(3, "a reset releases the image still on screen");
            factory.Released[2].Should().BeSameAs(factory.Created[2]);
        }
        finally
        {
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    [FixedAvaloniaFact]
    public void AvaloniaFactory_MakesBitmapOfThePageSize_AndReleaseDisposesIt()
    {
        using var source = new SKBitmap(20, 30);
        source.Erase(SKColors.Red);

        var image = AvaloniaThumbnailImageFactory.Instance.Create(source);

        var bitmap = image.Should().BeAssignableTo<Bitmap>().Subject;
        bitmap.PixelSize.Should().Be(new PixelSize(20, 30));
        AvaloniaThumbnailImageFactory.Instance.Release(bitmap);
        var read = () => bitmap.PixelSize;
        read.Should().Throw<ObjectDisposedException>("Release frees the bitmap's pixels");
    }

    [FixedAvaloniaFact]
    public void AvaloniaFactory_EmptyBitmap_GivesNoImage()
    {
        using var empty = new SKBitmap();
        AvaloniaThumbnailImageFactory.Instance.Create(empty).Should().BeNull();
    }

    private sealed class RecordingFactory : IThumbnailImageFactory
    {
        internal List<IImage> Created { get; } = [];
        internal List<IImage> Released { get; } = [];

        public IImage? Create(SKBitmap bitmap)
        {
            var image = new FakeImage(new Size(bitmap.Width, bitmap.Height));
            Created.Add(image);
            return image;
        }

        public void Release(IImage image) => Released.Add(image);
    }

    private sealed class FakeImage(Size size) : IImage
    {
        public Size Size { get; } = size;

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
        }
    }

    /// <summary>Runs every UI-thread call at once, so the test needs no dispatcher.</summary>
    private sealed class InlineUiThread : IUiThread
    {
        public void Post(Action action) => action();
        public void PostBackground(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> callback) => callback();

        public Task InvokeBackgroundAsync(Action action, CancellationToken cancellationToken)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
