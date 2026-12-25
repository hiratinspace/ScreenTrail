using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ScreenTrail.Core.Settings;
using ScreenTrail.Core.Shell;

namespace ScreenTrail.UI.Settings.About;

/// <summary>
/// The published pages about security (ST-167), in About and in Privacy: <see cref="AboutPanel.Links"/>,
/// and nothing at all, no gap either, while none is published.
/// </summary>
public partial class TrustLinks : UserControl
{
    public TrustLinks()
    {
        InitializeComponent();
        List.ItemsSource = AboutPanel.Links;
        Visibility = AboutPanel.Links.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrustLink link } && ExternalLinks.IsWebLink(link.Address))
        {
            _ = Process.Start(new ProcessStartInfo(link.Address.AbsoluteUri) { UseShellExecute = true });
        }
    }
}
