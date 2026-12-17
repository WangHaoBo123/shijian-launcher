using System.IO;
using System.Text.Json;
using Shijian.App.Interop;
using Shijian.App.Models;
using Shijian.App.Services;
using Xunit;

namespace Shijian.Tests;

public sealed class CommandIdsTests
{
    [Theory]
    [InlineData(CommandKind.Shortcut, "shortcut")]
    [InlineData(CommandKind.StartApp, "startapp")]
    [InlineData(CommandKind.File, "file")]
    [InlineData(CommandKind.Folder, "folder")]
    [InlineData(CommandKind.System, "system")]
    public void EncodeDecodeRoundTrips(CommandKind kind, string type)
    {
        var target = @"C:\Program Files\我的 应用\app.exe";

        var id = CommandIds.Encode(kind, target);
        var (decodedType, decodedTarget) = CommandIds.Decode(id);

        Assert.Equal(type, decodedType);
        Assert.Equal(target, decodedTarget);
        Assert.Equal(kind, CommandIds.KindFromType(decodedType));
    }

    [Fact]
    public void MalformedIdsDecodeToEmptyTarget()
    {
        Assert.Equal("", CommandIds.Decode("no-separator").Target);
        Assert.Equal("", CommandIds.Decode("shortcut:").Target);
        Assert.Equal("", CommandIds.Decode("shortcut:not base64!").Target);
    }

    [Theory]
    [InlineData(CommandKind.Folder, "Folder")]
    [InlineData(CommandKind.File, "File")]
    [InlineData(CommandKind.Shortcut, "AppWindow")]
    [InlineData(CommandKind.StartApp, "AppWindow")]
    public void IconNamesMatchTheElectronSchema(CommandKind kind, string icon)
    {
        Assert.Equal(icon, CommandIds.IconName(kind));
    }
}

public sealed class SettingsSerializationTests
{
    [Fact]
    public void PinnedCommandsSerialiseWithTheLegacyFields()
    {
        var settings = new LauncherSettings
        {
            Hotkey = "Ctrl+Alt+Space",
            KeepOpenAfterRun = true,
            LaunchAtStartup = true,
            Theme = "dark",
            Glass = false,
            PinnedCommands = new[]
            {
                new LauncherCommand
                {
                    Id = CommandIds.Encode(CommandKind.Folder, @"C:\Users\me\Docs"),
                    Title = "Docs",
                    Subtitle = @"C:\Users\me\Docs",
                    Keywords = new[] { "docs" },
                    Kind = CommandKind.Folder,
                    Target = @"C:\Users\me\Docs"
                }
            }
        };

        var json = SettingsStore.Serialize(settings);

        Assert.Contains("\"hotkey\": \"Ctrl+Alt+Space\"", json);
        Assert.Contains("\"type\": \"folder\"", json);
        Assert.Contains("\"icon\": \"Folder\"", json);
        Assert.Contains("\"iconDataUrl\": \"\"", json);
        Assert.Contains("\"glass\": false", json);

        // And the Electron-shaped output has to load back into the same model.
        var parsed = SettingsStore.Parse(json);
        Assert.Equal("Ctrl+Alt+Space", parsed.Hotkey);
        Assert.True(parsed.KeepOpenAfterRun);
        Assert.True(parsed.LaunchAtStartup);
        Assert.True(parsed.IsDark);
        Assert.False(parsed.Glass);
        Assert.Single(parsed.PinnedCommands);
        Assert.Equal(CommandKind.Folder, parsed.PinnedCommands[0].Kind);
        Assert.Equal(@"C:\Users\me\Docs", parsed.PinnedCommands[0].Target);
    }
}

public sealed class HotkeyParsingTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Space", 0x0003u, 0x20u)]
    [InlineData("ctrl+shift+f12", 0x0006u, 0x7Bu)]
    [InlineData("Win+Enter", 0x0008u, 0x0Du)]
    [InlineData("F5", 0x0000u, 0x74u)]
    [InlineData("PageDown", 0x0000u, 0x22u)]
    public void ParsesModifierAndKeySpecs(string spec, uint modifiers, uint key)
    {
        Assert.True(GlobalHotkey.TryParse(spec, out var parsedModifiers, out var parsedKey));
        Assert.Equal(modifiers, parsedModifiers);
        Assert.Equal(key, parsedKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+X")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+F25")]
    public void RejectsUnusableSpecs(string spec)
    {
        Assert.False(GlobalHotkey.TryParse(spec, out _, out _));
    }
}

public sealed class EverythingParseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingShortcutPathResolvesDirectly(bool quoted)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Shijian test {Guid.NewGuid():N}.lnk");
        File.WriteAllBytes(path, Array.Empty<byte>());
        try
        {
            using var search = new EverythingSearch();
            var command = Assert.Single(await search.SearchAsync(quoted ? $"\"{path}\"" : path));
            Assert.Equal(CommandKind.Shortcut, command.Kind);
            Assert.Equal(path, command.Target);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IReadOnlyList<LauncherCommand> Parse(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"shijian-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            return EverythingSearch.ParseExport(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SearchLimitCountsOnlyDistinctUsableResults()
    {
        var paths = Enumerable.Range(0, 40)
            .Select(i => $@"C:\Apps\item{i}.lnk")
            .Prepend(@"C:\Apps\item0.lnk")
            .Prepend(@"C:\Apps\node_modules\skip.lnk");
        var results = Parse(JsonSerializer.Serialize(paths.Select(filename =>
            new { name = Path.GetFileName(filename), filename })));
        Assert.Equal(32, results.Count);
        Assert.Equal(@"C:\Apps\item31.lnk", results[^1].Target);
    }

    [Fact]
    public void ShortcutsKeepTheirCleanedTitle()
    {
        var commands = Parse("""
            [
              { "name": "Google Chrome", "path": "C:\\Start Menu", "filename": "C:\\Start Menu\\Google Chrome.lnk" }
            ]
            """);

        var command = Assert.Single(commands);
        Assert.Equal(CommandKind.Shortcut, command.Kind);
        Assert.Equal("Google Chrome", command.Title);
        Assert.Equal(@"C:\Start Menu\Google Chrome.lnk", command.Target);
    }

    [Fact]
    public void NoisyFoldersAndDuplicatesAreDropped()
    {
        var commands = Parse("""
            [
              { "name": "a", "path": "C:\\project", "filename": "C:\\project\\node_modules\\a.lnk" },
              { "name": "b", "path": "C:\\Start Menu", "filename": "C:\\Start Menu\\b.lnk" },
              { "name": "b", "path": "C:\\Start Menu", "filename": "C:\\Start Menu\\b.lnk" }
            ]
            """);

        var command = Assert.Single(commands);
        Assert.Equal("b", command.Title);
    }

    [Fact]
    public void RealFoldersBecomeFolderCommands()
    {
        var folder = Path.GetTempPath().TrimEnd('\\');
        var commands = Parse($$"""
            [
              { "name": {{JsonSerializer.Serialize(folder)}}, "path": "", "filename": {{JsonSerializer.Serialize(folder)}} }
            ]
            """);

        var command = Assert.Single(commands);
        Assert.Equal(CommandKind.Folder, command.Kind);
    }

    [Fact]
    public void NonArrayPayloadIsEmpty()
    {
        Assert.Empty(Parse("""{"error":"nope"}"""));
    }
}
