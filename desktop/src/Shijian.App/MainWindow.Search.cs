using System.Windows;
using System.Windows.Threading;
using Shijian.App.Models;
using Shijian.App.Services;

namespace Shijian.App;

public partial class MainWindow
{
    private static readonly TimeSpan FileSearchDelay = TimeSpan.FromMilliseconds(250);
    private bool _globalSearch;

    private void SetSearchMode(bool global)
    {
        _globalSearch = global;
        ModeHint.Text = global ? "全盘  ·  Tab 返回" : "Tab  全盘搜索";
        SearchPlaceholder.Text = global ? "在所有磁盘中搜索" : "搜索应用、常用目录或完整路径";
        NoticeBar.Visibility = Visibility.Collapsed;
    }

    private DispatcherTimer? _noticeTimer;
    private DispatcherTimer _debounce = null!;
    private CancellationTokenSource? _searchCts;
    private int _searchGeneration;

    private void InitializeSearch()
    {
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) =>
        {
            _debounce.Stop();
            _ = RunSearchAsync();
        }, Dispatcher);
        _debounce.Stop();
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        CancelSearch();
        if (IsVisible && !_settingsOpen) _debounce.Start();
    }

    private void CancelSearch()
    {
        _debounce.Stop();
        _searchGeneration++;
        _searchCts?.Cancel();
        _searchCts = null;
    }

    private async Task RunSearchAsync()
    {
        CancelSearch();
        if (!IsVisible || _settingsOpen) return;
        var generation = _searchGeneration;
        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            ShowPinned();
            return;
        }

        var isAbsolutePath = EverythingSearch.AbsolutePath(query) is not null;
        if (!_globalSearch && !isAbsolutePath)
        {
            ShowResults(Ranker.Rank(_commands, query, MaxRows));
            return;
        }

        var global = _globalSearch;
        ShowResults(Array.Empty<LauncherCommand>(), waiting: true);
        var cancellation = new CancellationTokenSource();
        _searchCts = cancellation;

        IReadOnlyList<LauncherCommand> files;
        try
        {
            if (!isAbsolutePath)
                await Task.Delay(FileSearchDelay, cancellation.Token);
            files = await _everything.SearchAsync(query, cancellation.Token, allowEverything: global);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cancellation)) _searchCts = null;
            cancellation.Dispose();
        }

        if (generation != _searchGeneration) return;

        ShowResults(files);
        if (!global || files.Count > 0) return;

        if (_everything.Status == EverythingStatus.NotInstalled)
        {
            ShowNotice("文件搜索未启用：没有找到 es.exe。安装 Everything 的命令行工具后即可搜索文件。");
        }
        else if (_everything.Status == EverythingStatus.ClientUnavailable)
        {
            ShowNotice("文件搜索暂不可用：Everything 客户端没有在运行。");
        }
    }

    private void ShowNotice(string message)
    {
        NoticeText.Text = message;
        NoticeBar.Visibility = Visibility.Visible;

        _noticeTimer ??= new DispatcherTimer(
            TimeSpan.FromSeconds(5),
            DispatcherPriority.Background,
            (_, _) =>
            {
                _noticeTimer!.Stop();
                NoticeBar.Visibility = Visibility.Collapsed;
            },
            Dispatcher);

        _noticeTimer.Stop();
        _noticeTimer.Start();
    }
}
