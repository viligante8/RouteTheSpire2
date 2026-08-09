using System.Drawing;
using WinForms = System.Windows.Forms;

namespace RouteTheSpire2.App;

/// <summary>
/// System-tray icon + menu — port of the render.ps1 NotifyIcon. Uses WinForms
/// <c>NotifyIcon</c> (hosted from the WPF app) with a generated gold-circle glyph.
/// Menu: Settings, Overlay enabled (toggle), Engine log, Dump scene tree, Exit.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _enabledItem;

    public event Action? SettingsRequested;
    public event Action<bool>? EnabledToggled;
    public event Action? DumpRequested;
    public event Action? AboutRequested;
    public event Action? ExitRequested;

    public TrayIcon(bool enabled)
    {
        var menu = new WinForms.ContextMenuStrip();

        menu.Items.Add("Settings…", null, (_, _) => SettingsRequested?.Invoke());

        _enabledItem = new WinForms.ToolStripMenuItem("Overlay enabled")
        {
            Checked = enabled, CheckOnClick = true,
        };
        _enabledItem.Click += (_, _) => EnabledToggled?.Invoke(_enabledItem.Checked);
        menu.Items.Add(_enabledItem);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Engine log", null, (_, _) => OpenInNotepad(AppPaths.EngineLog));
        menu.Items.Add("Dump scene tree", null, (_, _) => DumpRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("About RouteTheSpire2…", null, (_, _) => AboutRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke());

        _icon = new WinForms.NotifyIcon
        {
            Text = "RouteTheSpire2",
            Icon = BuildIcon(),
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => SettingsRequested?.Invoke();
    }

    public void SetEnabled(bool enabled) => _enabledItem.Checked = enabled;

    public void ShowBalloonTip(string title, string text) =>
        _icon.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.Info);

    private static Icon BuildIcon()
    {
        using var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(255, 255, 200, 40), 2);
            g.DrawEllipse(pen, 2, 2, 11, 11);
            g.DrawLine(pen, 8, 3, 8, 12);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static void OpenInNotepad(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) System.IO.File.WriteAllText(path, "");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
