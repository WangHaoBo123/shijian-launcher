using System.Text;
using Shijian.App.Models;

namespace Shijian.App.Services;

/// <summary>
/// Command ids are "type:base64url(target)" in both builds, so pins written here stay
/// readable by the Electron version (and vice versa).
/// </summary>
internal static class CommandIds
{
    public static string Encode(CommandKind kind, string target) =>
        $"{TypeName(kind)}:{Base64UrlEncode(target)}";

    public static (string Type, string Target) Decode(string id)
    {
        var separator = id.IndexOf(':');
        if (separator <= 0 || separator == id.Length - 1) return ("", "");

        var type = id[..separator];
        var encoded = id[(separator + 1)..];

        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            var padding = base64.Length % 4;
            if (padding > 0) base64 = base64.PadRight(base64.Length + (4 - padding), '=');
            return (type, Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
        }
        catch
        {
            return (type, "");
        }
    }

    public static CommandKind KindFromType(string type) => type switch
    {
        "startapp" => CommandKind.StartApp,
        "file" => CommandKind.File,
        "folder" => CommandKind.Folder,
        "system" => CommandKind.System,
        _ => CommandKind.Shortcut
    };

    /// <summary>"type" as stored in settings.json, shared by Encode and the settings writer.</summary>
    public static string TypeName(CommandKind kind) => kind switch
    {
        CommandKind.StartApp => "startapp",
        CommandKind.File => "file",
        CommandKind.Folder => "folder",
        CommandKind.System => "system",
        _ => "shortcut"
    };

    /// <summary>Legacy icon name the Electron renderer used; kept for file compatibility.</summary>
    public static string IconName(CommandKind kind) => kind switch
    {
        CommandKind.Folder => "Folder",
        CommandKind.File => "File",
        _ => "AppWindow"
    };

    private static string Base64UrlEncode(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}
