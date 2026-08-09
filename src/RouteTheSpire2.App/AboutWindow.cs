using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RouteTheSpire2.App;

/// <summary>
/// Minimal About dialog: version, a manual "Check for Updates" action (bypasses the
/// updater's 12h throttle), and a link to the GitHub repo.
/// </summary>
public sealed class AboutWindow : Window
{
    private readonly TextBlock _status;
    private readonly Button _checkBtn;
    private readonly Action<string> _log;

    public AboutWindow(Action<string> log)
    {
        _log = log;

        Title = "About RouteTheSpire2";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(30, 30, 40));
        Foreground = Brushes.White;

        var gold = new SolidColorBrush(Color.FromRgb(255, 200, 40));

        var panel = new StackPanel { Margin = new Thickness(20) };

        panel.Children.Add(new TextBlock
        {
            Text = "RouteTheSpire2",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = gold,
            Margin = new Thickness(0, 0, 0, 4),
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"Version {Updater.CurrentVersion}",
            Margin = new Thickness(0, 0, 0, 12),
        });

        var link = new TextBlock
        {
            Text = "View on GitHub",
            Foreground = gold,
            Cursor = System.Windows.Input.Cursors.Hand,
            TextDecorations = TextDecorations.Underline,
            Margin = new Thickness(0, 0, 0, 16),
        };
        link.MouseLeftButtonUp += (_, _) => OpenUrl("https://github.com/viligante8/RouteTheSpire2");
        panel.Children.Add(link);

        _checkBtn = new Button { Content = "Check for Updates", Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
        _checkBtn.Click += async (_, _) => await OnCheckForUpdates();
        panel.Children.Add(_checkBtn);

        _status = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        panel.Children.Add(_status);

        var close = new Button { Content = "Close", Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);

        Content = panel;
    }

    private async Task OnCheckForUpdates()
    {
        _checkBtn.IsEnabled = false;
        _status.Text = "Checking…";

        var result = await Updater.CheckAndApplyAsync(_log, force: true);

        _status.Text = result switch
        {
            UpdateResult.UpToDate => $"You're up to date (v{Updater.CurrentVersion}).",
            UpdateResult.Installing => "Update found — installing now, the app will restart shortly.",
            UpdateResult.Error => "Check failed — see the engine log for details.",
            _ => _status.Text,
        };
        _checkBtn.IsEnabled = true;
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* best effort */ }
    }
}
