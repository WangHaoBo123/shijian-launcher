using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Shijian.App.Interop;
using Shijian.App.Models;
using Shijian.App.Services;
using Shijian.App.ViewModels;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfKeyboard = System.Windows.Input.Keyboard;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseButtonState = System.Windows.Input.MouseButtonState;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace Shijian.App;

public partial class MainWindow : Window
{
    private const int MaxRows = EverythingSearch.MaxResults;

    private static readonly bool NoAutoHide = Environment.GetEnvironmentVariable("SHIJIAN_NO_AUTOHIDE") == "1";

    private LauncherSettings _settings;
    internal IReadOnlyList<string> SearchFolders => _settings.SearchFolders;
    private readonly EverythingSearch _everything = new();
    private readonly IconService _icons = new();
    private readonly ObservableCollection<ResultItem> _rows = new();
    private readonly ObservableCollection<ResultItem> _pinnedRows = new();

    private IReadOnlyList<LauncherCommand> _commands;
    private ResultItem? _dragSource;
    private Point _dragStart;
    private bool _settingsOpen;
    private bool _syncingToggles;
    private bool _suppressDeactivateHide;
    private IntPtr _handle;

    public MainWindow(LauncherSettings settings, IReadOnlyList<LauncherCommand> commands)
    {
        _settings = settings;
        _commands = commands;
        InitializeComponent();

        ResultsList.ItemsSource = _rows;
        PinnedGrid.ItemsSource = _pinnedRows;

        PinnedScroll.ScrollChanged += (_, _) => RefreshVisibleIcons();
        ResultsList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => RefreshVisibleIcons()));
        DpiChanged += (_, _) => RefreshVisibleIcons();
        InitializeSearch();

        ApplyTheme();
        StartDiagnostics();
        IsVisibleChanged += OnIsVisibleChanged;
        LocationChanged += (_, _) => { _glass?.InvalidateRegion(); _composition?.Follow(); };
        SizeChanged += (_, _) => { _glass?.InvalidateRegion(); _composition?.Follow(); };
        Loaded += (_, _) =>
        {
            var initialQuery = Environment.GetEnvironmentVariable("SHIJIAN_QUERY");
            if (!string.IsNullOrEmpty(initialQuery)) SearchBox.Text = initialQuery;
        };
    }

    // ---------------------------------------------------------------- theme

    private void ApplyTheme()
    {
        var dark = _settings.IsDark;

        Background = !_settings.Glass || NoGlass ? Brush(dark ? "#222226" : "#F1F1F3") : Brushes.Transparent;
        Panel.Background = Brush(dark ? "#73000000" : "#1FFFFFFF");
        Panel.BorderBrush = Brush(dark ? "#1AFFFFFF" : "#2EFFFFFF");
        SearchFrame.Background = Brush(dark ? "#1AFFFFFF" : "#2AFFFFFF");
        SearchFrame.BorderBrush = Brush(dark ? "#17FFFFFF" : "#46FFFFFF");

        var text = Brush(dark ? "#F3F3F7" : "#1D1D1F");
        var muted = Brush(dark ? "#CFCFD6" : "#86868B");

        TitleText.Foreground = text;
        SearchBox.Foreground = text;
        SearchBox.CaretBrush = Brush(dark ? "#0A84FF" : "#007AFF");
        SearchBox.SelectionBrush = Brush(dark ? "#4C0A84FF" : "#4C007AFF");
        SearchPlaceholder.Foreground = muted;
        SearchGlyph.Foreground = muted;

        Resources["RowTitleBrush"] = text;
        Resources["RowSubtitleBrush"] = muted;
        Resources["RowHoverBrush"] = Brush(dark ? "#14FFFFFF" : "#0B000000");
        Resources["SwitchOffBrush"] = Brush(dark ? "#5A5A5E" : "#D2D2D7");
        Resources["SwitchOnBrush"] = Brush(dark ? "#30D158" : "#34C759");
        Resources["ScrollThumbBrush"] = Brush(dark ? "#40FFFFFF" : "#33000000");
        Resources["ScrollThumbHoverBrush"] = Brush(dark ? "#66FFFFFF" : "#55000000");
    }

    private static WpfBrush Brush(string hex)
    {
        var brush = new WpfSolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    // ---------------------------------------------------------------- views

    private bool IsSearching => SearchBox.Text.Trim().Length > 0;

    private void ShowPinned()
    {
        if (_settingsOpen) return;

        if (_rows.Count > 0) _rows.Clear();
        UpdateRows(_pinnedRows, _settings.PinnedCommands);

        PinnedScroll.Visibility = _pinnedRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = Visibility.Collapsed;
        EmptyState.Text = "还没有固定项目，右键搜索结果即可固定";
        EmptyState.Visibility = _pinnedRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshVisibleIcons();
    }

    private void ShowResults(IReadOnlyList<LauncherCommand> commands, bool waiting = false)
    {
        if (_settingsOpen) return;

        var selectedId = (ResultsList.SelectedItem as ResultItem)?.Command.Id;

        // Keep the current selection when the cached index is refreshed.
        if (UpdateRows(_rows, commands))
        {
            var selected = _rows.FirstOrDefault(item =>
                string.Equals(item.Command.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            ResultsList.SelectedItem = selected ?? _rows.FirstOrDefault();
        }

        ResultsList.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PinnedScroll.Visibility = Visibility.Collapsed;
        EmptyState.Text = waiting ? "搜索中…" : _globalSearch ? "没有找到匹配的文件" : "没有本地结果，按 Tab 搜索全盘";
        EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshVisibleIcons();
    }

    internal static bool UpdateRows(ObservableCollection<ResultItem> rows, IReadOnlyList<LauncherCommand> commands)
    {
        bool changed = false;
        for (int i = 0; i < commands.Count; i++)
        {
            var next = commands[i];
            if (i < rows.Count && rows[i].Command.Id == next.Id && rows[i].Title == next.Title
                && rows[i].Subtitle == next.Subtitle) continue;

            changed = true;
            var index = i + 1;
            while (index < rows.Count && rows[index].Command.Id != next.Id) index++;
            if (index < rows.Count && rows[index].Title == next.Title && rows[index].Subtitle == next.Subtitle)
                rows.Move(index, i);
            else
                rows.Insert(i, new ResultItem { Command = next, Icon = IconService.Fallback });
        }
        if (rows.Count > commands.Count) changed = true;
        while (rows.Count > commands.Count) rows.RemoveAt(rows.Count - 1);
        return changed;
    }

    private static readonly IReadOnlySet<string> EmptyPaths = new HashSet<string>();

    // The grid has six 110-DIP tiles per row. The virtualized list scrolls in
    // pixels with 46-DIP rows and two 1-DIP margins. Preload one page ahead.
    private void RefreshVisibleIcons()
    {
        if (!IsVisible || _settingsOpen) return;
        var tiles = PinnedScroll.Visibility == Visibility.Visible;
        var rows = tiles ? _pinnedRows : _rows;
        var columns = tiles ? 6 : 1;
        var height = tiles ? 110 : 48;
        var scroll = tiles ? PinnedScroll : FindChild<ScrollViewer>(ResultsList);
        var viewport = scroll?.ViewportHeight > 0 ? scroll.ViewportHeight : 460;
        var offset = scroll?.VerticalOffset ?? 0;
        var first = (int)(offset / height) * columns;
        var end = Math.Min(rows.Count, (int)Math.Ceiling((offset + viewport * 2) / height) * columns);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var size = Math.Clamp((int)Math.Ceiling((tiles ? 52 : 26) * scale / 16) * 16, 32, 128);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = first; i < end; i++)
        {
            var item = rows[i];
            var path = ShellPathFor(item.Command);
            paths.Add(path);
            if (item.IconPixels == size) continue;
            item.IconPixels = size;
            if (_icons.Peek(path, size) is { } icon) item.Icon = icon;
            else _ = LoadIconAsync(item, path, size);
        }
        _icons.CancelQueuedExcept(paths);
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private async Task LoadIconAsync(ResultItem item, string path, int size)
    {
        try
        {
            var icon = await _icons.GetAsync(path, size);
            if (item.IconPixels == size) item.Icon = icon;
        }
        catch (OperationCanceledException)
        {
            if (item.IconPixels != size) return;
            item.IconPixels = 0;
            // A very fast toggle can bring an item back before cancellation resumes.
            if (IsVisible && !_settingsOpen && (_pinnedRows.Contains(item) || _rows.Contains(item)))
                RefreshVisibleIcons();
        }
    }

    private static string ShellPathFor(LauncherCommand command) => command.Kind == CommandKind.StartApp
        ? ShellApps.Prefix + command.Target
        : command.Target;

    // ---------------------------------------------------------------- data

    public void UpdateIndex(IReadOnlyList<LauncherCommand> commands)
    {
        _commands = commands;
        if (IsVisible && IsSearching && !_settingsOpen && !_globalSearch &&
            EverythingSearch.AbsolutePath(SearchBox.Text.Trim()) is null) _ = RunSearchAsync();
    }

    // ---------------------------------------------------------------- actions

    private void Execute(ResultItem item)
    {
        // An old row can still be visible during the input debounce.
        if (_settingsOpen || _debounce.IsEnabled) return;
        try
        {
            if (string.IsNullOrWhiteSpace(item.Command.Target))
            {
                ShowNotice("此项目没有可用的启动路径，请重新搜索并固定。");
                return;
            }
            if (item.Command.Kind == CommandKind.StartApp ||
                item.Command.Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                start.ArgumentList.Add(ShellPathFor(item.Command));
                Process.Start(start)?.Dispose();
            }
            else if (item.Command.Kind != CommandKind.Shortcut || !ShellApps.TryLaunchShortcut(item.Command.Target))
            {
                Process.Start(new ProcessStartInfo(item.Command.Target) { UseShellExecute = true })?.Dispose();
            }
        }
        catch (Exception exception)
        {
            Log.Write($"run failed: {exception.GetType().Name} 0x{exception.HResult:X8}");
            ShowNotice("无法打开这个项目，请检查目标是否存在，或在设置中刷新应用列表。");
            return;
        }

        if (!_settings.KeepOpenAfterRun) Hide();
    }

    private void TogglePin(LauncherCommand command)
    {
        var pinned = _settings.PinnedCommands.ToList();
        var index = pinned.FindIndex(item => item.Id == command.Id);

        if (index >= 0) pinned.RemoveAt(index);
        else pinned.Add(command);

        _settings = _settings with { PinnedCommands = pinned };
        SettingsStore.Save(_settings);
        if (!IsSearching) ShowPinned();
    }

    private void MovePin(string sourceId, string targetId)
    {
        var pinned = _settings.PinnedCommands.ToList();
        var from = pinned.FindIndex(item => item.Id == sourceId);
        var to = pinned.FindIndex(item => item.Id == targetId);
        if (from < 0 || to < 0 || from == to) return;

        var moved = pinned[from];
        pinned.RemoveAt(from);
        pinned.Insert(to, moved);

        _settings = _settings with { PinnedCommands = pinned };
        SettingsStore.Save(_settings);
        ShowPinned();
    }

    private void RunAsAdmin(ResultItem item)
    {
        try
        {
            var target = item.Command.Target;
            if (string.IsNullOrEmpty(target)) return;

            Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = true,
                Verb = "runas"
            })?.Dispose();
        }
        catch (Exception exception)
        {
            Log.Write($"runas: failed: {exception.Message}");
        }
    }

    private void OpenLocation(ResultItem item)
    {
        try
        {
            var target = item.Command.Target;
            if (string.IsNullOrEmpty(target)) return;

            if (item.Command.Kind == CommandKind.Folder || Directory.Exists(target))
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            }
            else
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true })?.Dispose();
            }
        }
        catch (Exception exception)
        {
            Log.Write($"reveal: failed: {exception.Message}");
        }
    }

    // ---------------------------------------------------------------- menus

    private void ShowItemMenu(FrameworkElement source, ResultItem item)
    {
        var pinned = _settings.PinnedCommands.Any(command => command.Id == item.Command.Id);
        var menu = new ContextMenu { PlacementTarget = source, Placement = PlacementMode.MousePoint };

        var pinItem = new MenuItem { Header = pinned ? "取消固定" : "固定到菜单" };
        pinItem.Click += (_, _) => TogglePin(item.Command);
        menu.Items.Add(pinItem);

        menu.Items.Add(new Separator());

        var adminItem = new MenuItem
        {
            Header = "以管理员身份运行",
            IsEnabled = item.Command.Kind is not (CommandKind.Folder or CommandKind.StartApp or CommandKind.System)
        };
        adminItem.Click += (_, _) => RunAsAdmin(item);
        menu.Items.Add(adminItem);

        var revealItem = new MenuItem
        {
            Header = "打开所在目录",
            IsEnabled = item.Command.Kind is not (CommandKind.StartApp or CommandKind.System)
        };
        revealItem.Click += (_, _) => OpenLocation(item);
        menu.Items.Add(revealItem);

        menu.IsOpen = true;
    }

    private void Results_PreviewMouseRightButtonDown(object sender, WpfMouseButtonEventArgs e)
    {
        if (FindDataContext<ResultItem>(e.OriginalSource as DependencyObject) is { } item)
        {
            ResultsList.SelectedItem = item;
            ShowItemMenu(ResultsList, item);
            e.Handled = true;
        }
    }

    private void Results_PreviewMouseLeftButtonUp(object sender, WpfMouseButtonEventArgs e)
    {
        if (FindDataContext<ResultItem>(e.OriginalSource as DependencyObject) is not { } item) return;

        ResultsList.SelectedItem = item;
        Execute(item);
        e.Handled = true;
    }

    private void Pinned_PreviewMouseRightButtonDown(object sender, WpfMouseButtonEventArgs e)
    {
        if (FindDataContext<ResultItem>(e.OriginalSource as DependencyObject) is { } item)
        {
            ShowItemMenu(PinnedGrid, item);
            e.Handled = true;
        }
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is ResultItem item) Execute(item);
    }

    // ---------------------------------------------------------------- drag reorder

    private void Pinned_PreviewMouseLeftButtonDown(object sender, WpfMouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragSource = FindDataContext<ResultItem>(e.OriginalSource as DependencyObject);
    }

    private void Pinned_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != WpfMouseButtonState.Pressed || _dragSource is null) return;

        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6) return;

        var source = _dragSource;
        _dragSource = null;
        DragDrop.DoDragDrop(PinnedGrid, source, DragDropEffects.Move);
    }

    private void Pinned_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _dragSource is null && e.Data.GetDataPresent(typeof(ResultItem))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Pinned_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(ResultItem)) is not ResultItem source) return;
        if (FindDataContext<ResultItem>(e.OriginalSource as DependencyObject) is not { } target) return;

        MovePin(source.Command.Id, target.Command.Id);
        e.Handled = true;
    }

    private static T? FindDataContext<T>(DependencyObject? source) where T : class
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: T match }) return match;
            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    // ---------------------------------------------------------------- window

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _handle = new WindowInteropHelper(this).Handle;

        // Keep the launcher out of Alt+Tab.
        var exStyle = (long)NativeMethods.GetWindowLongPtr(_handle, NativeMethods.GwlExStyle);
        var newStyle = (exStyle | NativeMethods.WsExToolWindow) & ~NativeMethods.WsExAppWindow;
        NativeMethods.SetWindowLongPtr(_handle, NativeMethods.GwlExStyle, (IntPtr)newStyle);

        // The window itself is opaque (the snapshot covers it), so DWM can round it and
        // draw a real shadow while WPF keeps hardware rendering.
        var round = NativeMethods.DwmWindowCornerRound;
        NativeMethods.DwmSetWindowAttribute(_handle, NativeMethods.DwmwaWindowCornerPreference, ref round, sizeof(int));
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (IsLoaded)
        {
            SearchBox.Focus();
            WpfKeyboard.Focus(SearchBox);
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_suppressDeactivateHide || NoAutoHide) return;
        Hide();
    }

    protected override void OnPreviewKeyDown(WpfKeyEventArgs e)
    {
        if (_settingsOpen && e.Key != WpfKey.Escape)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        // Enter can arrive before the 80 ms timer. Resolve the current text
        // first, and never launch a result from the previous query.
        if (e.Key == WpfKey.Enter && _debounce.IsEnabled)
        {
            e.Handled = true;
            // A disk search must show its result before another Enter can open it.
            if (IsSearching && RunSearchAsync().IsCompletedSuccessfully &&
                ResultsList.SelectedItem is ResultItem current)
                Execute(current);
            return;
        }
        switch (e.Key)
        {
            case WpfKey.Tab when !_settingsOpen && WpfKeyboard.Modifiers == ModifierKeys.None:
                SetSearchMode(!_globalSearch);
                _ = RunSearchAsync();
                e.Handled = true;
                return;

            case WpfKey.Escape:
                if (_settingsOpen)
                {
                    CloseSettings();
                }
                else if (SearchBox.Text.Length > 0)
                {
                    SearchBox.Text = "";
                }
                else
                {
                    Hide();
                }

                e.Handled = true;
                return;

            case WpfKey.Enter:
                if (IsSearching)
                {
                    if (ResultsList.SelectedItem is ResultItem item) Execute(item);
                }
                else if (_pinnedRows.Count > 0)
                {
                    Execute(_pinnedRows[0]);
                }

                e.Handled = true;
                return;

            case WpfKey.Down when IsSearching:
                MoveSelection(1);
                e.Handled = true;
                return;

            case WpfKey.Up when IsSearching:
                MoveSelection(-1);
                e.Handled = true;
                return;

            case WpfKey.Home when IsSearching:
                MoveSelectionTo(0);
                e.Handled = true;
                return;

            case WpfKey.End when IsSearching:
                MoveSelectionTo(_rows.Count - 1);
                e.Handled = true;
                return;

            case WpfKey.PageDown when IsSearching:
                MoveSelection(6);
                e.Handled = true;
                return;

            case WpfKey.PageUp when IsSearching:
                MoveSelection(-6);
                e.Handled = true;
                return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void MoveSelectionTo(int index)
    {
        if (_rows.Count == 0) return;

        ResultsList.SelectedIndex = Math.Clamp(index, 0, _rows.Count - 1);
        ResultsList.ScrollIntoView(ResultsList.SelectedItem);
    }

    private void MoveSelection(int delta)
    {
        if (_rows.Count == 0) return;

        MoveSelectionTo(ResultsList.SelectedIndex + delta);
    }

    public void ShowLauncher()
    {
        // Clear before leaving settings or showing the window so the old query cannot restart.
        SetSearchMode(false);
        SearchBox.Text = string.Empty;
        CancelSearch();
        _noticeTimer?.Stop();
        NoticeBar.Visibility = Visibility.Collapsed;
        if (_settingsOpen) CloseSettings();
        else ShowPinned();

        _suppressDeactivateHide = true;
        try
        {
            if (_handle == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();
            PlaceOnCursorMonitor();
            Show();
            Topmost = true;
            Activate();
            WindowActivation.Activate(new WindowInteropHelper(this).Handle);
        }
        finally
        {
            _suppressDeactivateHide = false;
        }

        SearchBox.Focus();
        WpfKeyboard.Focus(SearchBox);
        _composition?.Follow();
        RefreshVisibleIcons();
    }

    public void Toggle()
    {
        if (IsVisible && IsActive)
        {
            Hide();
            return;
        }

        ShowLauncher();
    }

    private void PlaceOnCursorMonitor()
    {
        var area = WindowActivation.CursorWorkArea();
        var dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX <= 0 || dpi.DpiScaleY <= 0) return;

        var width = Width * dpi.DpiScaleX;
        var height = Height * dpi.DpiScaleY;
        Left = (area.X + (area.Width - width) / 2) / dpi.DpiScaleX;
        Top = (area.Y + (area.Height - height) / 2) / dpi.DpiScaleY;
    }
}
