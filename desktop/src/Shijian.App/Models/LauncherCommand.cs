namespace Shijian.App.Models;

public enum CommandKind
{
    Shortcut,
    StartApp,
    File,
    Folder,
    System
}

/// <summary>One launchable item; mirrors the Electron renderer's LauncherCommand.</summary>
public sealed record LauncherCommand
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string Subtitle { get; init; } = "";

    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();

    public CommandKind Kind { get; init; }

    /// <summary>Path, AppUserModelId or shell target, depending on Kind.</summary>
    public required string Target { get; init; }

    public bool IsApp => Kind is CommandKind.Shortcut or CommandKind.StartApp or CommandKind.System;
}
