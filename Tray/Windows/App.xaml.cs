using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace DenonRemote.Tray.Windows;

/// <summary>
/// The tray icon. A left-click opens the <see cref="Flyout"/> above the tray, the way
/// Windows' own volume and network icons do; a right-click gives the plain menu.
///
///   DenonRemoteTray.exe              the tray icon
///   DenonRemoteTray.exe --self-test  run the tray's checks; the exit code is the answer
/// </summary>
public partial class App : Application
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "DenonRemoteTray";

    private TrayModel _model = null!;
    private WinForms.NotifyIcon _tray = null!;
    private Flyout _flyout = null!;
    private DateTime _hidden = DateTime.MinValue;
    private string? _icon;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--self-test"))
        {
            Shutdown(TrayChecks.Run());
            return;
        }

        if (!SingleInstance.TryAcquire())      // already in the tray
        {
            Shutdown();
            return;
        }

        RenewStartAtLogin();

        _model = new TrayModel(TraySettings.Load(), ServerProgram);

        _flyout = new Flyout(_model);
        _flyout.Deactivated += (_, _) => { _flyout.Hide(); _hidden = DateTime.Now; };

        _tray = new WinForms.NotifyIcon { Visible = true, ContextMenuStrip = new WinForms.ContextMenuStrip() };
        _tray.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button != WinForms.MouseButtons.Left) return;
            // The click that lands on the icon while the panel is open has already
            // closed it by taking the focus away: don't open it straight back up.
            if ((DateTime.Now - _hidden).TotalMilliseconds < 250) return;
            _flyout.Open();
        };

        // The taskbar can change between light and dark while this runs.
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => { _icon = null; Redraw(); });

        _model.Changed += () => Dispatcher.BeginInvoke(Redraw);
        Redraw();
        _model.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray is not null) _tray.Visible = false;
        _model?.Dispose();       // stops the copy of the app this tray started, if it did
        base.OnExit(e);
    }

    /// <summary>The app's own program sits beside this one in the download.</summary>
    private static string? ServerProgram()
    {
        if (Environment.GetEnvironmentVariable("DENONREMOTE_SERVER") is { Length: > 0 } named) return named;
        var beside = Path.Combine(AppContext.BaseDirectory, "DenonRemote.exe");
        return File.Exists(beside) ? beside : null;
    }

    // ---------------------------------------------------------------- the icon

    private void Redraw()
    {
        var view = _model.View;

        var icon = (view.Reachable ? "tray.png" : "tray-warn.png") + (view.AllStandby ? ":dim" : "");
        if (icon != _icon)
        {
            _icon = icon;
            var old = _tray.Icon;
            _tray.Icon = MakeIcon(view.Reachable ? "tray.png" : "tray-warn.png", view.AllStandby ? 0.45 : 1);
            old?.Dispose();
        }

        var text = !view.Reachable
            ? view.Problem ?? "Denon Remote"
            : view.Receivers.Count == 0
                ? "Denon Remote - no receivers yet"
                : "Denon Remote - " + string.Join(", ", view.Receivers.Select(r => r.Name + ": " + r.Status switch
                {
                    ReceiverStatus.On => "on",
                    ReceiverStatus.Standby => "standby",
                    _ => "not answering",
                }));
        _tray.Text = text.Length > 120 ? text[..119] + "…" : text;      // Windows refuses longer ones

        if (_flyout.IsVisible) _flyout.Show(view);
    }

    /// <summary>
    /// The drawing is a black shape with transparency. Windows does not recolour tray
    /// icons the way a Mac does, so it is painted white for a dark taskbar and black
    /// for a light one.
    /// </summary>
    private static Drawing.Icon MakeIcon(string resource, double alpha)
    {
        var light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0) is int value && value != 0;
        var shade = light ? 0 : 255;

        using var stream = typeof(App).Assembly.GetManifestResourceStream(resource)!;
        using var source = new Drawing.Bitmap(stream);
        using var bitmap = new Drawing.Bitmap(32, 32, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, 0, 0, 32, 32);
        }
        for (var y = 0; y < 32; y++)
            for (var x = 0; x < 32; x++)
                bitmap.SetPixel(x, y, Drawing.Color.FromArgb((int)(bitmap.GetPixel(x, y).A * alpha), shade, shade, shade));

        var handle = bitmap.GetHicon();
        try { return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    // ---------------------------------------------------------------- right-click menu

    private void BuildMenu()
    {
        var view = _model.View;
        var menu = _tray.ContextMenuStrip!;
        menu.Items.Clear();

        if (!view.Reachable && view.Problem is { } problem)
        {
            menu.Items.Add(new WinForms.ToolStripMenuItem(problem) { Enabled = false });
            menu.Items.Add("Try again", null, (_, _) => _model.Retry());
            menu.Items.Add(new WinForms.ToolStripSeparator());
        }

        var open = new WinForms.ToolStripMenuItem("Open Denon Remote") { Enabled = view.Reachable };
        open.Click += (_, _) => OpenPages();
        menu.Items.Add(open);
        menu.Items.Add("Server address…", null, (_, _) => AskAddress());

        var login = new WinForms.ToolStripMenuItem("Start at login") { Checked = StartAtLogin };
        login.Click += (_, _) => StartAtLogin = !StartAtLogin;
        menu.Items.Add(login);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Shutdown());
    }

    private void OpenPages()
    {
        try { Process.Start(new ProcessStartInfo(_model.PageAddress) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void AskAddress()
    {
        var box = new TextBox { Text = TrayModel.Shown(_model.View.Address), MinWidth = 300 };
        var error = new TextBlock
        {
            Text = "That does not look like an address. Try something like 10.0.1.5:5080.",
            Foreground = System.Windows.Media.Brushes.Crimson, Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        };
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);

        var panel = new StackPanel { Margin = new Thickness(20), Width = 340 };
        panel.Children.Add(new TextBlock { Text = "Where is Denon Remote running?", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "The address of the app, such as 10.0.1.5:5080. Leave it at localhost to have the tray start its own copy on this PC.",
            Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12),
        });
        panel.Children.Add(box);
        panel.Children.Add(error);
        panel.Children.Add(buttons);

        var window = new Window
        {
            Title = "Denon Remote",
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            Topmost = true,
        };

        save.Click += (_, _) =>
        {
            if (_model.SetAddress(box.Text)) window.Close();
            else error.Visibility = Visibility.Visible;
        };

        window.Loaded += (_, _) => { window.Activate(); box.Focus(); box.SelectAll(); };
        window.ShowDialog();
    }

    // ---------------------------------------------------------------- start at login

    /// <summary>A value under the user's Run key naming this program: no service, no installer.</summary>
    private static bool StartAtLogin
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value && Environment.ProcessPath is { } program) key.SetValue(RunName, $"\"{program}\"");
                else key.DeleteValue(RunName, throwOnMissingValue: false);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // The menu shows what is true afterwards.
            }
        }
    }

    /// <summary>The value names the program by its path, so it is rewritten if the folder has moved.</summary>
    private static void RenewStartAtLogin()
    {
        if (StartAtLogin) StartAtLogin = true;
    }
}
