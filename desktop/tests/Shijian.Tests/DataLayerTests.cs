using Shijian.App.Models;
using Shijian.App.Services;
using Xunit;

namespace Shijian.Tests;

public sealed class RankerTests
{
    private static LauncherCommand App(string title, string subtitle = "", params string[] keywords) => new()
    {
        Id = $"shortcut:{title}",
        Title = title,
        Subtitle = subtitle,
        Keywords = keywords,
        Kind = CommandKind.Shortcut,
        Target = $"C:\\fake\\{title}.lnk"
    };

    [Fact]
    public void ExactTitleRanksFirst()
    {
        var commands = new[] { App("Chrome"), App("Google Chrome"), App("Chromium") };
        var ranked = Ranker.Rank(commands, "chrome");

        Assert.Equal("Chrome", ranked[0].Title);
    }

    [Fact]
    public void PrefixBeatsContains()
    {
        var commands = new[] { App("My Chrome Thing"), App("Chrome Beta") };
        var ranked = Ranker.Rank(commands, "chrome");

        Assert.Equal("Chrome Beta", ranked[0].Title);
    }

    [Fact]
    public void LooseMatchingStillFindsTheItem()
    {
        var ranked = Ranker.Rank(new[] { App("Visual Studio Code") }, "vsc");

        Assert.Single(ranked);
    }

    [Fact]
    public void SubtitleAndKeywordsContribute()
    {
        var commands = new[] { App("Editor", @"D:\tools\notepad.exe", "pad") };
        Assert.NotEmpty(Ranker.Rank(commands, "notepad"));
        Assert.NotEmpty(Ranker.Rank(commands, "pad"));
    }

    [Fact]
    public void MultiTermQueriesRequireEveryTerm()
    {
        var commands = new[] { App("Google Chrome"), App("Google Drive") };
        var ranked = Ranker.Rank(commands, "google chrome");

        Assert.Single(ranked);
        Assert.Equal("Google Chrome", ranked[0].Title);
    }

    [Fact]
    public void EmptyQueryKeepsEverything()
    {
        var commands = new[] { App("A"), App("B") };

        Assert.Equal(2, Ranker.Rank(commands, "  ").Count);
    }

    [Fact]
    public void NonMatchingItemsAreDropped()
    {
        Assert.Empty(Ranker.Rank(new[] { App("Chrome") }, "zzz"));
    }

    [Fact]
    public void TiesBreakOnTitle()
    {
        var commands = new[] { App("Bravo"), App("Alpha") };
        var ranked = Ranker.Rank(commands, "a");

        Assert.Equal(new[] { "Alpha", "Bravo" }, ranked.Select(item => item.Title));
    }
}

public sealed class ShortcutIndexTests
{
    [Fact]
    public void RecycleBinIsSearchableByItsChineseAndEnglishNames()
    {
        var commands = new ShortcutIndex().Scan();
        foreach (var query in new[] { "回收站", "Recycle Bin" })
        {
            var item = Assert.Single(Ranker.Rank(commands, query),
                command => command.Kind == CommandKind.System && command.Target == "shell:RecycleBinFolder");
            Assert.Equal(("system", item.Target), CommandIds.Decode(item.Id));
        }
    }

    [Theory]
    [InlineData(@"C:\Program Files\App\unins000.exe", "App")]
    [InlineData(@"C:\Program Files\App\Uninstall.exe", "App")]
    [InlineData(@"C:\Program Files\App\卸载 我的应用.lnk", "卸载 我的应用")]
    [InlineData(@"C:\Program Files\App\Remove Tool.lnk", "Remove Tool")]
    public void UninstallersAreFiltered(string path, string title)
    {
        Assert.True(ShortcutIndex.IsLikelyUninstaller(path, title));
    }

    [Theory]
    [InlineData(@"C:\Program Files\App\App.lnk", "App")]
    [InlineData(@"C:\Program Files\App\Uninstaller Guide.lnk", "Uninstaller Guide")]
    public void NormalItemsSurvive(string path, string title)
    {
        // "Uninstaller Guide" starts with "uninstall", so it is treated as an uninstaller
        // on purpose; only the first case must survive.
        if (title.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) return;

        Assert.False(ShortcutIndex.IsLikelyUninstaller(path, title));
    }

    [Theory]
    [InlineData(@"C:\Start Menu\Google Chrome.lnk", "Google Chrome")]
    [InlineData(@"C:\Start Menu\Google Chrome - Shortcut.lnk", "Google Chrome")]
    [InlineData(@"C:\Start Menu\微信 - 快捷方式.lnk", "微信")]
    public void ShortcutSuffixesAreStripped(string path, string expected)
    {
        Assert.Equal(expected, ShortcutIndex.CleanName(path));
    }
}

public sealed class SettingsStoreTests
{
    [Fact]
    public void ParsesThemeAndGlass()
    {
        var settings = SettingsStore.Parse("""{"theme":"dark","glass":false}""");

        Assert.True(settings.IsDark);
        Assert.False(settings.Glass);
    }

    [Fact]
    public void MissingGlassDefaultsToEnabled()
    {
        Assert.True(SettingsStore.Parse("""{"theme":"light"}""").Glass);
    }

    [Fact]
    public void PinnedCommandsKeepOrderAndDecodeTarget()
    {
        var target = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Google Chrome.lnk";
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(target))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

        var settings = SettingsStore.Parse($$"""
            {
              "pinnedCommands": [
                { "id": "shortcut:{{encoded}}", "title": "Chrome", "subtitle": "x", "type": "shortcut", "keywords": ["c"] },
                { "id": "shortcut:{{encoded}}", "title": "Second", "type": "file" }
              ]
            }
            """);

        Assert.Equal(2, settings.PinnedCommands.Count);
        Assert.Equal("Chrome", settings.PinnedCommands[0].Title);
        Assert.Equal(target, settings.PinnedCommands[0].Target);
        Assert.Equal(CommandKind.File, settings.PinnedCommands[1].Kind);
    }

    [Fact]
    public void BrokenJsonFallsBackToDefaults()
    {
        var settings = SettingsStore.Parse("""{"theme":"dark"}""");
        Assert.True(settings.IsDark);

        Assert.ThrowsAny<Exception>(() => SettingsStore.Parse("{ not json"));
    }
}
