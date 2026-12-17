using System.Collections.ObjectModel;
using System.IO;
using Shijian.App;
using Shijian.App.Models;
using Shijian.App.Services;
using Shijian.App.ViewModels;
using Xunit;

namespace Shijian.Tests;

public sealed class ResidentTests
{
    [Fact]
    public async Task LocalQueriesCannotStartTheFileClient()
    {
        using var service = new EverythingSearch();
        Assert.Empty(await service.SearchAsync("some query"));
        Assert.Empty(await service.SearchAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
        Assert.Empty(await service.SearchAsync(" ", allowEverything: true));
        Assert.Equal(EverythingStatus.Unknown, service.Status);
    }

    [Fact]
    public void OldSettingsGetToolsButExplicitEmptyStaysEmpty()
    {
        var legacy = SettingsStore.Parse("{}");
        Assert.Equal(@"D:\tools", Assert.Single(legacy.SearchFolders));
        var saved = SettingsStore.Serialize(legacy with { SearchFolders = [] });
        Assert.Empty(SettingsStore.Parse(saved).SearchFolders);
    }

    [Fact]
    public void FoldersNormalizeDuplicatesAndIgnorePartialNames()
    {
        var current = SettingsStore.Parse("""
            {"searchFolders":["D:\\tools\\","d:\\TOOLS","relative","C:\\",null]}
            """);
        Assert.Equal(new[] { @"D:\tools", @"C:\" }, current.SearchFolders);
        Assert.Equal(current.SearchFolders, SettingsStore.Parse(SettingsStore.Serialize(current)).SearchFolders);
    }

    [Fact]
    public void CustomFoldersKeepShortcutsInSubfoldersAndOnlyTopLevelProgramsAndDirectories()
    {
        using var temp = new Fixture();
        var sub = Directory.CreateDirectory(Path.Combine(temp.Path, "Sub.1")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(sub, "Deeper")).FullName;
        foreach (var item in new[] { "Launch.lnk", "Editor.exe", "Notes.txt", "uninstall.exe" })
            File.WriteAllText(Path.Combine(temp.Path, item), "");
        foreach (var item in new[] { "Launch.lnk", "Deep.exe", "Read.url", "Other.appref-ms" })
            File.WriteAllText(Path.Combine(nested, item), "");

        var commands = new ShortcutIndex().Scan([temp.Path, temp.Path])
            .Where(x => x.Target.StartsWith(temp.Path, StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Equal(6, commands.Length);
        Assert.Equal(2, commands.Count(x => x.Title == "Launch"));
        Assert.Contains(commands, x => x.Title == "Sub.1" && x.Kind == CommandKind.Folder);
        Assert.Contains(commands, x => x.Title == "Editor" && x.Kind == CommandKind.File);
        Assert.Contains(commands, x => x.Title == "Read");
        Assert.Contains(commands, x => x.Title == "Other");
        Assert.Empty(ShortcutIndex.EnumerateEntries(Path.Combine(temp.Path, "missing"), true));
    }

    [Fact]
    public void SupersededScanCancelsInsteadOfPublishingStaleRows()
    {
        using var temp = new Fixture();
        Assert.Throws<OperationCanceledException>(() =>
            ShortcutIndex.EnumerateEntries(temp.Path, true, new CancellationToken(true)).ToArray());
    }

    [Fact]
    public void IndexCacheChecksRootsAndCanRecoverFromPartialData()
    {
        using var temp = new Fixture();
        var path = Path.Combine(temp.Path, "index.json");
        var cache = new IndexCache(path);
        var roots = new[] { temp.Path };
        cache.Save(roots, [Entry("first")], default);
        Assert.Null(cache.Load([]));
        Assert.Equal("first", Assert.Single(cache.Load(roots)!).Title);
        Assert.Throws<OperationCanceledException>(() =>
            cache.Save(roots, [Entry("stale")], new CancellationToken(true)));
        Assert.Equal("first", Assert.Single(cache.Load(roots)!).Title);
        File.WriteAllText(path, "{");
        Assert.Null(cache.Load(roots));
    }

    [Fact]
    public void ResultMovesReuseItemsAndChangedNamesAreRefreshed()
    {
        var items = new ObservableCollection<ResultItem>();
        var first = Entry("A");
        var second = Entry("B");
        MainWindow.UpdateRows(items, [first, second]);
        var previous = items[1];
        Assert.False(MainWindow.UpdateRows(items, [first, second]));
        Assert.True(MainWindow.UpdateRows(items, [second, first]));
        Assert.Same(previous, items[0]);
        MainWindow.UpdateRows(items, [second with { Title = "renamed" }]);
        Assert.Equal("renamed", Assert.Single(items).Title);
    }

    [Fact]
    public async Task IconCacheRefreshesRecencyAndSeparatesSizes()
    {
        using var temp = new Fixture();
        var service = new IconService();
        string Name(int i) => Path.Combine(temp.Path, $"{i}.txt");
        for (int i = 0; i < 96; i++) await service.GetAsync(Name(i));
        Assert.NotNull(service.Peek(Name(0)));
        Assert.Null(service.Peek(Name(0), 32));
        await service.GetAsync(Name(0), 32);
        Assert.Null(service.Peek(Name(1)));
        Assert.NotNull(service.Peek(Name(0)));
        Assert.NotNull(service.Peek(Name(0), 32));
    }

    private static LauncherCommand Entry(string id) => new() { Id = id, Title = id, Target = id };

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("Shijian-test-");
        public string Path => _dir.FullName;
        public void Dispose() => _dir.Delete(true);
    }
}
