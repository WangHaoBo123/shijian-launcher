using System.IO;
using System.Text.Json;
using Shijian.App.Models;

namespace Shijian.App.Services;

internal sealed class IndexCache(string path)
{
    private sealed record Snapshot(string[] Roots, LauncherCommand[] Items);
    public DateTime LastWrite => File.GetLastWriteTimeUtc(path);
    public static readonly IndexCache Current = new(Path.Combine(SettingsStore.LocalDirectory, "index-v2.json"));

    public LauncherCommand[]? Load(IReadOnlyList<string> roots)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var input = File.OpenRead(path);
            var data = JsonSerializer.Deserialize<Snapshot>(input);
            if (data?.Roots is null || !data.Roots.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase)
                || data.Items is null || data.Items.Any(x => x is null || x.Title is null || x.Id is null
                    || x.Target is null || x.Subtitle is null || x.Keywords is null || x.Keywords.Any(k => k is null)))
                return null;
            return data.Items;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Save(IReadOnlyList<string> roots, IReadOnlyList<LauncherCommand> items, CancellationToken token)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var output = File.Create(temp))
                JsonSerializer.Serialize(output, new Snapshot(roots.ToArray(), items.ToArray()));
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
