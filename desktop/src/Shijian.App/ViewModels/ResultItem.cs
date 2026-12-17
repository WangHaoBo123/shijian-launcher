using System.ComponentModel;
using System.Windows.Media;
using Shijian.App.Models;

namespace Shijian.App.ViewModels;

/// <summary>One row in the result list; the icon arrives after the row is shown.</summary>
public sealed class ResultItem : INotifyPropertyChanged
{
    private ImageSource? _icon;
    internal int IconPixels { get; set; }

    public required LauncherCommand Command { get; init; }

    public string Title => Command.Title;

    public string Subtitle => Command.Subtitle;

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
