using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Unit;

/// <summary>The app's one recent-files list (#2381): its MRU rules, without a window.</summary>
public sealed class RecentFilesListTests
{
    private static RecentFilesList Create(InMemoryRecentFilesStore store) =>
        new(store, NullLogger<RecentFilesList>.Instance);

    [Fact]
    public void Add_PutsTheFileFirst_WithoutADuplicate_AndSaves()
    {
        var store = new InMemoryRecentFilesStore();
        var list = Create(store);

        list.Add("/a.pdf");
        list.Add("/b.pdf");
        list.Add("/a.pdf");

        list.Files.Should().Equal("/a.pdf", "/b.pdf");
        store.Stored.Should().Equal("/a.pdf", "/b.pdf");
    }

    [Fact]
    public void Add_KeepsTheNewestTen()
    {
        var store = new InMemoryRecentFilesStore();
        var list = Create(store);

        for (var i = 0; i < 12; i++)
            list.Add($"/{i}.pdf");

        list.Files.Should().HaveCount(RecentFilesList.MaxCount);
        list.Files[0].Should().Be("/11.pdf");
        list.Files.Should().NotContain("/0.pdf").And.NotContain("/1.pdf");
    }

    [Fact]
    public void Remove_SavesOnlyWhenTheFileWasListed()
    {
        var store = new InMemoryRecentFilesStore();
        var list = Create(store);
        list.Add("/a.pdf");
        var saves = store.SaveCount;

        list.Remove("/not-listed.pdf");
        store.SaveCount.Should().Be(saves);

        list.Remove("/a.pdf");
        list.Files.Should().BeEmpty();
        store.Stored.Should().BeEmpty();
    }

    /// <summary>#2446: entries that share a file name are told apart by their folder.</summary>
    [Fact]
    public void MenuLabels_AddTheFolder_OnlyToEntriesThatShareAName()
    {
        RecentFilesList.MenuLabels(
            ["/docs/smoke/irs-w9.pdf", "/docs/federal/irs-w9.pdf", "/docs/a.pdf", "/x/same/b.pdf", "/y/same/b.pdf"])
            .Should().Equal(
                "irs-w9.pdf — smoke",
                "irs-w9.pdf — federal",
                "a.pdf",
                "b.pdf — /x/same",
                "b.pdf — /y/same");
    }
}
