using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>Saved signature pictures and how they are made (#2587).</summary>
[Collection("AvaloniaTests")]
public sealed class SignatureStoreTests : IDisposable
{
    private readonly SignatureStore _store = new(NullLogger<SignatureStore>.Instance);

    public SignatureStoreTests() => Clear();

    public void Dispose() => Clear();

    private static void Clear()
    {
        if (Directory.Exists(AppPaths.SignaturesDir))
            Directory.Delete(AppPaths.SignaturesDir, recursive: true);
    }

    private static DecodedStampImage Picture() =>
        SignaturePictures.FromStrokes([[new Point(10, 10), new Point(60, 30), new Point(110, 10)]], NewSignatureDialogViewModel.BlueInk)!;

    [Fact]
    public void ASavedSignature_ComesBackWithItsPicture()
    {
        var picture = Picture();
        var saved = _store.Add(picture, "Mine", initials: false)!;

        var other = new SignatureStore(NullLogger<SignatureStore>.Instance);
        other.Usual(initials: false).Should().Be(saved);
        other.Usual(initials: true).Should().BeNull();
        var loaded = other.LoadPicture(saved.Id)!;
        (loaded.Width, loaded.Height).Should().Be((picture.Width, picture.Height));
        loaded.Alpha.Should().Equal(picture.Alpha);
    }

    [Fact]
    public void OtherAccountsCannotOpenTheFolder()
    {
        if (OperatingSystem.IsWindows())
            return;
        // Also when something else made the folder first.
        Directory.CreateDirectory(AppPaths.SignaturesDir);
        File.SetUnixFileMode(AppPaths.SignaturesDir, (UnixFileMode)0b111_101_101);

        _store.Add(Picture(), "Mine", initials: false).Should().NotBeNull();

        File.GetUnixFileMode(AppPaths.SignaturesDir).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void TheFirstOfEachKindIsUsual_AndDeletingItPassesThatOn()
    {
        var first = _store.Add(Picture(), "Signature", initials: false)!;
        var second = _store.Add(Picture(), "Signature", initials: false)!;
        var initials = _store.Add(Picture(), "Initials", initials: true)!;
        (first.IsUsual, second.IsUsual, initials.IsUsual).Should().Be((true, false, true));
        second.Name.Should().Be("Signature 2");

        _store.MakeUsual(second.Id).Should().BeTrue();
        _store.Usual(initials: false)!.Id.Should().Be(second.Id);
        _store.Usual(initials: true)!.Id.Should().Be(initials.Id);

        _store.Delete(second.Id).Should().BeTrue();
        _store.Usual(initials: false)!.Id.Should().Be(first.Id);
        Directory.GetFiles(AppPaths.SignaturesDir, "*.png").Should().HaveCount(2, "the picture is deleted too");
    }

    [Fact]
    public void ADamagedList_IsMadeAgainFromThePictures()
    {
        var saved = _store.Add(Picture(), "Mine", initials: false)!;
        File.WriteAllText(Path.Combine(AppPaths.SignaturesDir, "signatures.json"), "{ not json");

        _store.List().Should().ContainSingle().Which.Id.Should().Be(saved.Id);
        File.Exists(Path.Combine(AppPaths.SignaturesDir, "signatures.json.damaged")).Should().BeTrue();
    }

    [Fact]
    public void ADrawnSignature_IsCroppedToItsInk_AndNoWiderThanTheLimit()
    {
        var small = Picture();
        small.Width.Should().Be((int)Math.Ceiling((100 + 2 * SignaturePictures.PenWidth) * 4));

        var wide = SignaturePictures.FromStrokes([[new Point(0, 50), new Point(900, 60)]], NewSignatureDialogViewModel.BlackInk)!;
        wide.Width.Should().Be(SignaturePictures.MaxWidth);
        SignaturePictures.FromStrokes([], NewSignatureDialogViewModel.BlackInk).Should().BeNull();
    }

    [Fact]
    public void ATypedName_SaysWhichLettersTheFontLacks()
    {
        SignaturePictures.MissingLetters("José Núñez").Should().BeEmpty();
        SignaturePictures.MissingLetters("山田 Ann 山").Should().Equal("山", "田");
        SignaturePictures.FromText("   ", NewSignatureDialogViewModel.BlackInk).Should().BeNull();
        SignaturePictures.FromText(string.Concat(Enumerable.Repeat("Long Name ", 10)), NewSignatureDialogViewModel.BlackInk)!
            .Width.Should().BeLessThanOrEqualTo(SignaturePictures.MaxWidth + 10);
    }

    [Fact]
    public void APhotoOnGreyPaper_KeepsOnlyTheInk()
    {
        const int width = 200, height = 100;
        var rgb = Enumerable.Repeat((byte)215, width * height * 3).ToArray();
        for (var y = 40; y < 60; y++)
            for (var x = 50; x < 150; x++)
                for (var c = 0; c < 3; c++)
                    rgb[(y * width + x) * 3 + c] = 20;
        var path = Path.Combine(Path.GetTempPath(), $"excise-ink-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, SignaturePictures.ToPng(new DecodedStampImage(rgb, null, width, height)));
        try
        {
            var cropped = SignaturePictures.FromFile(path, removePaper: true)!;
            (cropped.Width, cropped.Height).Should().Be((102, 22), "the ink and a pixel of room");
            var whole = SignaturePictures.FromFile(path, removePaper: false)!;
            (whole.Width, whole.Height).Should().Be((width, height));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
