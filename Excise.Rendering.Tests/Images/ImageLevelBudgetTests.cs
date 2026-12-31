using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Xunit;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2422: kept image levels are counted against a byte budget, and the levels of the
/// image drawn least recently are dropped first when it is exceeded. Each test owns
/// its budget; the shared one serves every render in the process.
/// </summary>
[Trait("Kind", "Unit")]
public class ImageLevelBudgetTests
{
    [Fact]
    public void PastTheBudget_TheLeastRecentlyDrawnLevelsGoFirst()
    {
        var budget = new ImageLevelBudget(100);
        var (a, b, c) = (Kept(budget, 40), Kept(budget, 40), Kept(budget, 40));

        a.Entry.Should().BeNull("a was drawn least recently");
        a.Charge.Should().BeNull();
        b.Entry.Should().NotBeNull();
        c.Entry.Should().NotBeNull();
        budget.ChargedBytes.Should().Be(80);
    }

    [Fact]
    public void ADrawFromKeptLevels_MakesThemTheMostRecent()
    {
        var budget = new ImageLevelBudget(100);
        var a = Kept(budget, 40);
        var b = Kept(budget, 40);
        budget.Touch(a);
        budget.Touch(a); // already the most recent: nothing moves
        Kept(budget, 40);

        a.Entry.Should().NotBeNull();
        b.Entry.Should().BeNull("b is now the least recently drawn");
    }

    [Fact]
    public void AnImageLargerThanTheBudget_IsKeptWhileItIsTheLatest()
    {
        var budget = new ImageLevelBudget(10);
        var big = Kept(budget, 40);
        big.Entry.Should().NotBeNull("the slot just charged is never the one dropped");
        budget.ChargedBytes.Should().Be(40);

        var small = Kept(budget, 5);
        big.Entry.Should().BeNull();
        small.Entry.Should().NotBeNull();
        budget.ChargedBytes.Should().Be(5);
    }

    [Fact]
    public void RebuiltLevels_ReplaceTheirCharge_AndAReleaseUncounts()
    {
        var budget = new ImageLevelBudget(100);
        var a = Kept(budget, 40);
        budget.Keep(a, 30);
        budget.ChargedBytes.Should().Be(30);

        budget.Release(a);
        budget.Release(a); // twice is harmless
        budget.ChargedBytes.Should().Be(0);
        a.Charge.Should().BeNull();
        budget.Touch(a); // an uncounted slot has no place to move
    }

    [Fact]
    public void ASlotWhoseBuildIsRunning_IsSkipped_AndDroppedByALaterTrim()
    {
        var budget = new ImageLevelBudget(100);
        var busy = Kept(budget, 60);
        using var held = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            lock (busy)
            {
                held.Set();
                done.Wait();
            }
        });
        holder.Start();
        held.Wait();

        var b = Kept(budget, 60);
        busy.Entry.Should().NotBeNull("a trim never waits for another slot's build");
        budget.ChargedBytes.Should().Be(120);

        done.Set();
        holder.Join();
        var c = Kept(budget, 10);
        busy.Entry.Should().BeNull();
        b.Entry.Should().NotBeNull();
        c.Entry.Should().NotBeNull();
        budget.ChargedBytes.Should().Be(70);
    }

    [Fact]
    public void ACollectedSlot_IsUncountedByTheNextTrim()
    {
        var budget = new ImageLevelBudget(100);
        KeepAndForget(budget, 80);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var a = Kept(budget, 50);
        a.Entry.Should().NotBeNull();
        budget.ChargedBytes.Should().Be(50);
    }

    [Fact]
    public void LoweringTheBudget_TrimsAtTheNextCharge()
    {
        var budget = new ImageLevelBudget(100);
        var a = Kept(budget, 40);
        budget.ByteBudget = 50;
        budget.ByteBudget.Should().Be(50);
        var b = Kept(budget, 20);
        a.Entry.Should().BeNull();
        b.Entry.Should().NotBeNull();

        var zero = () => budget.ByteBudget = 0;
        zero.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void TheSharedCache_ChargesWhatItStores_AndUnchargesWhatItForgets()
    {
        var image = new Excise.Objects.Primitives.PdfStream(new Excise.Objects.Primitives.PdfDictionary(), new byte[64]);
        var request = new RawSampleImageDecodeRequest(
            new byte[64], 8, 8, 8, Excise.Objects.ColorSpaces.PdfColorSpace.DeviceGray, 1, null, null);
        var levels = RawSampleImageDecoder.BuildLevels(request, 1)!;
        var key = ImageLevelCache.KeyFor(image, request, "DeviceGray")!;
        var slot = ImageLevelCache.SlotFor(image);
        lock (slot)
        {
            ImageLevelCache.Store(image, slot, key, request.Samples, levels);
            slot.Charge.Should().NotBeNull();
            slot.Charge!.Bytes.Should().Be(levels.Bytes);
        }

        ImageLevelCache.Forget(image).Should().Be(levels.Bytes);
        slot.Charge.Should().BeNull();
        ImageLevelCache.Budget.ByteBudget.Should().Be(ImageLevelCache.DefaultByteBudget);
    }

    private static ImageLevelCache.Slot Kept(ImageLevelBudget budget, long bytes)
    {
        var slot = new ImageLevelCache.Slot { Entry = Entry };
        lock (slot)
            budget.Keep(slot, bytes);
        return slot;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void KeepAndForget(ImageLevelBudget budget, long bytes) => Kept(budget, bytes);

    private static readonly ImageLevelCache.Entry Entry = BuildEntry();

    private static ImageLevelCache.Entry BuildEntry()
    {
        var request = new RawSampleImageDecodeRequest(
            new byte[16], 4, 4, 8, Excise.Objects.ColorSpaces.PdfColorSpace.DeviceGray, 1, null, null);
        return new ImageLevelCache.Entry(
            new WeakReference<byte[]>([]), new WeakReference<byte[]>([]), false,
            ImageLevelCache.KeyFor(new Excise.Objects.Primitives.PdfStream(new Excise.Objects.Primitives.PdfDictionary(), []), request, "DeviceGray")!,
            RawSampleImageDecoder.BuildLevels(request, 1)!);
    }
}
