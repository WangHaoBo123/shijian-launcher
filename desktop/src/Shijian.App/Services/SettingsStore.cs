using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shijian.App.Models;

namespace Shijian.App.Services;

public sealed record LauncherSettings
{
    public string Hotkey { get; init; } = "DoubleAlt";

    public bool KeepOpenAfterRun { get; init; }

    public IReadOnlyList<LauncherCommand> PinnedCommands { get; init; } = Array.Empty<LauncherCommand>();

    public bool LaunchAtStartup { get; init; }

    public string Theme { get; init; } = "light";

    public bool Glass { get; init; } = true;

    public IReadOnlyList<string> SearchFolders { get; init; } = new[] { @"D:\tools" };

    public bool IsDark => Theme == "dark";
}

/// <summary>
/// Reads and writes the same settings.json the Electron build uses, so the rewrite keeps
/// the user's pinned items and preferences.
/// </summary>
internal static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        // Keep "+" in hotkeys and Chinese titles readable in the file.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Keep the UI and the native host on the same roaming profile.
    public static string FilePath => Path.Combine(
        Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "拾简",
        "settings.json");

    internal static string LocalDirectory => Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Shijian");

    public static LauncherSettings Load()
    {
        try
        {
            return Parse(File.ReadAllText(FilePath));
        }
        catch
        {
            return new LauncherSettings();
        }
    }

    public static LauncherSettings Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        return new LauncherSettings
        {
            Hotkey = ReadString(root, "hotkey") is { Length: > 0 } hotkey ? hotkey : "DoubleAlt",
            KeepOpenAfterRun = ReadBool(root, "keepOpenAfterRun"),
            LaunchAtStartup = ReadBool(root, "launchAtStartup"),
            Theme = ReadString(root, "theme") == "dark" ? "dark" : "light",
            Glass = !root.TryGetProperty("glass", out var glass) || glass.ValueKind != JsonValueKind.False,
            PinnedCommands = ReadPinned(root),
            SearchFolders = root.TryGetProperty("searchFolders", out var folders) && folders.ValueKind == JsonValueKind.Array
                ? ReadStrings(root, "searchFolders").Where(Path.IsPathFullyQualified)
                    .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : new LauncherSettings().SearchFolders
        };
    }

    public static void Save(LauncherSettings settings)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);

        var temporary = $"{FilePath}.tmp";
        File.WriteAllText(temporary, Serialize(settings));
        File.Move(temporary, FilePath, true);
    }

    /// <summary>Same shape the Electron build writes: camelCase, no nulls, two-space indent.</summary>
    internal static string Serialize(LauncherSettings settings) =>
        JsonSerializer.Serialize(SettingsFile.From(settings), Options);

    private sealed class SettingsFile
    {
        [JsonPropertyName("hotkey")]
        public string Hotkey { get; init; } = "DoubleAlt";

        [JsonPropertyName("keepOpenAfterRun")]
        public bool KeepOpenAfterRun { get; init; }

        [JsonPropertyName("pinnedCommands")]
        public IReadOnlyList<PinnedFile> PinnedCommands { get; init; } = Array.Empty<PinnedFile>();

        [JsonPropertyName("launchAtStartup")]
        public bool LaunchAtStartup { get; init; }

        [JsonPropertyName("theme")]
        public string Theme { get; init; } = "light";

        [JsonPropertyName("glass")]
        public bool Glass { get; init; } = true;

        public required IReadOnlyList<string> SearchFolders { get; init; }

        public static SettingsFile From(LauncherSettings settings) => new()
        {
            Hotkey = settings.Hotkey,
            KeepOpenAfterRun = settings.KeepOpenAfterRun,
            PinnedCommands = settings.PinnedCommands.Select(PinnedFile.From).ToArray(),
            LaunchAtStartup = settings.LaunchAtStartup,
            Theme = settings.Theme,
            Glass = settings.Glass,
            SearchFolders = settings.SearchFolders
        };
    }

    private sealed class PinnedFile
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = "";

        [JsonPropertyName("title")]
        public string Title { get; init; } = "";

        [JsonPropertyName("subtitle")]
        public string Subtitle { get; init; } = "";

        [JsonPropertyName("keywords")]
        public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();

        [JsonPropertyName("icon")]
        public string Icon { get; init; } = "AppWindow";

        [JsonPropertyName("iconDataUrl")]
        public string IconDataUrl { get; init; } = "";

        [JsonPropertyName("type")]
        public string Type { get; init; } = "shortcut";

        public static PinnedFile From(LauncherCommand command) => new()
        {
            Id = command.Id,
            Title = command.Title,
            Subtitle = command.Subtitle,
            Keywords = command.Keywords,
            Icon = CommandIds.IconName(command.Kind),
            Type = CommandIds.TypeName(command.Kind)
        };
    }

    private static IReadOnlyList<LauncherCommand> ReadPinned(JsonElement root)
    {
        if (!root.TryGetProperty("pinnedCommands", out var pinned) || pinned.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LauncherCommand>();
        }

        var result = new List<LauncherCommand>();
        foreach (var item in pinned.EnumerateArray())
        {
            var title = ReadString(item, "title");
            var id = ReadString(item, "id");
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(id)) continue;

            result.Add(new LauncherCommand
            {
                Id = id,
                Title = title,
                Subtitle = ReadString(item, "subtitle"),
                Keywords = ReadStrings(item, "keywords"),
                // The Electron build stores the kind in "type"; fall back to the id prefix
                // for hand-written or older entries.
                Kind = CommandIds.KindFromType(
                    ReadString(item, "type") is { Length: > 0 } type ? type : CommandIds.Decode(id).Type),
                Target = CommandIds.Decode(id).Target
            });
        }

        return result;
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool ReadBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static IReadOnlyList<string> ReadStrings(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? "")
            .Where(item => item.Length > 0)
            .ToArray();
    }
}

