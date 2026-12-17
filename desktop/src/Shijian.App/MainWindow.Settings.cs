using System.Windows;
using System.Windows.Controls;
using Shijian.App.Services;

namespace Shijian.App;

public partial class MainWindow
{
    private TextBox HotkeyBox = null!;
    private CheckBox KeepOpenToggle = null!, StartupToggle = null!, GlassToggle = null!;
    private ComboBox FolderList = null!;

    private void EnsureSettingsView()
    {
        if (SettingsView.Children.Count != 0) return;
        var view = (FrameworkElement)((DataTemplate)SettingsView.Resources["SettingsTemplate"]).LoadContent();
        HotkeyBox = (TextBox)view.FindName("HotkeyBox");
        KeepOpenToggle = (CheckBox)view.FindName("KeepOpenToggle");
        StartupToggle = (CheckBox)view.FindName("StartupToggle");
        GlassToggle = (CheckBox)view.FindName("GlassToggle");
        FolderList = (ComboBox)view.FindName("FolderList");
        SettingsView.Children.Add(view);
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => Hide();

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void Back_Click(object sender, RoutedEventArgs e) => CloseSettings();

    private async void RefreshIndex_Click(object sender, RoutedEventArgs e)
    {
        _everything.ClearCache();
        _icons.Clear();
        foreach (var item in _pinnedRows.Concat(_rows)) item.IconPixels = 0;
        var refreshed = await ((App)Application.Current).RefreshIndexAsync();
        if (_settingsOpen && IsVisible)
            ShowNotice(refreshed ? "已刷新本地索引" : "索引刷新未完成，请稍后重试。");
    }

    private void About_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ShowAbout();

    private void Exit_Click(object sender, RoutedEventArgs e) =>
        Application.Current.Shutdown(((App)Application.Current).Resident is null ? 0 : Interop.ResidentLink.ExitAll);

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        UpdateSettings(_settings with { Theme = _settings.IsDark ? "light" : "dark" });
        ApplyTheme();
    }

    public void OpenSettings()
    {
        CancelSearch();
        _icons.CancelQueuedExcept(EmptyPaths);
        EnsureSettingsView();
        _settingsOpen = true;
        SearchFrame.Visibility = Visibility.Collapsed;
        PinnedScroll.Visibility = Visibility.Collapsed;
        ResultsList.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;

        _syncingToggles = true;
        KeepOpenToggle.IsChecked = _settings.KeepOpenAfterRun;
        StartupToggle.IsChecked = _settings.LaunchAtStartup;
        GlassToggle.IsChecked = _settings.Glass;
        HotkeyBox.Text = _settings.Hotkey;
        FolderList.ItemsSource = _settings.SearchFolders;
        FolderList.SelectedIndex = 0;
        _syncingToggles = false;
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择常用目录" };
        _suppressDeactivateHide = true;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
        }
        finally { _suppressDeactivateHide = false; }
        var path = System.IO.Path.TrimEndingDirectorySeparator(dialog.FolderName);
        if (_settings.SearchFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        await ChangeFoldersAsync(_settings.SearchFolders.Append(path).ToArray());
    }

    private async void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is string selected)
            await ChangeFoldersAsync(_settings.SearchFolders.Where(path => path != selected).ToArray());
    }

    private async Task ChangeFoldersAsync(string[] paths)
    {
        UpdateSettings(_settings with { SearchFolders = paths });
        FolderList.ItemsSource = paths;
        FolderList.SelectedIndex = paths.Length - 1;
        await ((App)Application.Current).RefreshIndexAsync();
    }

    private void ApplyHotkey_Click(object sender, RoutedEventArgs e)
    {
        var spec = HotkeyBox.Text.Trim();
        if (spec.Length == 0) spec = Hotkeys.DefaultSpec;

        var resident = ((App)Application.Current).Resident;
        string error;
        if (resident is null ? Hotkeys.Apply(spec, out error) : resident.Bind(spec, out error))
        {
            UpdateSettings(_settings with { Hotkey = spec });
            ShowNotice($"快捷键已设为 {spec}");
        }
        else
        {
            HotkeyBox.Text = _settings.Hotkey;
            ShowNotice(error);
        }
    }

    private void CloseSettings()
    {
        _settingsOpen = false;
        SettingsView.Visibility = Visibility.Collapsed;
        SearchFrame.Visibility = Visibility.Visible;

        if (IsSearching) _ = RunSearchAsync();
        else ShowPinned();

        SearchBox.Focus();
        System.Windows.Input.Keyboard.Focus(SearchBox);
    }

    private void Setting_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingToggles || !IsLoaded) return;

        var keepOpen = KeepOpenToggle.IsChecked == true;
        var startup = StartupToggle.IsChecked == true;
        var glass = GlassToggle.IsChecked == true;

        if (glass != _settings.Glass)
        {
            UpdateSettings(_settings with { Glass = glass });
            ApplyTheme();
            if (glass)
            {
                StartGlass();
            }
            else
            {
                StopGlass();
                ReleaseGlassDevice();
                Backdrop.Source = null;
            }
        }

        if (startup != _settings.LaunchAtStartup)
        {
            UpdateSettings(_settings with { LaunchAtStartup = startup });
            Autostart.SetEnabled(startup);
        }

        if (keepOpen != _settings.KeepOpenAfterRun)
        {
            UpdateSettings(_settings with { KeepOpenAfterRun = keepOpen });
        }
    }

    private void UpdateSettings(LauncherSettings settings)
    {
        _settings = settings;
        try
        {
            SettingsStore.Save(settings);
        }
        catch (Exception exception)
        {
            Log.Write($"settings: save failed: {exception.Message}");
        }
    }
}
