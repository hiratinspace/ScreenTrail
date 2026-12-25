using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenTrail.Core.Settings;

namespace ScreenTrail.UI.Settings.About;

/// <summary>Settings → About (ST-167), bound over <see cref="AboutPanel"/>.</summary>
public sealed partial class AboutViewModel : ObservableObject
{
    private readonly AboutPanel _panel;
    private readonly Action<string> _copy;

    public AboutViewModel(AboutPanel panel, Action<string>? copy = null)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
        _copy = copy ?? Clipboard.SetText;
        Refresh();
    }

    [ObservableProperty]
    public partial string Version { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Channel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Backend { get; private set; } = string.Empty;

    /// <summary>Said once Copy has run; empty before.</summary>
    [ObservableProperty]
    public partial string Copied { get; private set; } = string.Empty;

    public void Refresh()
    {
        Version = _panel.Version;
        Channel = _panel.Channel;
        Backend = _panel.Backend;
    }

    [RelayCommand]
    private void Copy()
    {
        _copy(_panel.ToClipboardText());
        Copied = "Copied to the clipboard.";
    }
}
