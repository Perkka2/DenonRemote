using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DenonRemote.Tray.Windows;

/// <summary>One receiver in the drop-down: its name behind a status dot.</summary>
public sealed class ReceiverRow(ApiReceiver receiver)
{
    public string Id { get; } = receiver.Id;
    public string Name { get; } = receiver.Name;

    // A green dot for on, grey for standby, a red disc with "!" when not answering.
    public Brush DotBrush { get; } = receiver.Status switch
    {
        ReceiverStatus.On => Brushes.LimeGreen,
        ReceiverStatus.Standby => Brushes.Gray,
        _ => Brushes.Crimson,
    };
    public double DotSize { get; } = receiver.Status == ReceiverStatus.NotAnswering ? 14 : 9;
    public Visibility MarkVisibility { get; } =
        receiver.Status == ReceiverStatus.NotAnswering ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// The panel that opens above the tray on a left-click: the receiver's switches,
/// volume, what is playing and its inputs. It stays open while it is used and closes
/// when something else is clicked.
/// </summary>
public partial class Flyout : Window
{
    private readonly TrayModel _model;
    private bool _updating;
    private DateTime _slid = DateTime.MinValue;
    private string? _artShown;

    public Flyout(TrayModel model)
    {
        _model = model;
        InitializeComponent();
        SizeChanged += (_, _) => Place();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Hide(); };
    }

    public void Open()
    {
        Show(_model.View);
        Show();
        UpdateLayout();
        Place();
        Activate();
    }

    /// <summary>Bottom-right, just above the taskbar - where Windows puts its own panels.</summary>
    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 12;
        Top = area.Bottom - ActualHeight - 12;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Windows 11's rounded corners and shadow for a window without a title bar.
        var round = 2;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // ---------------------------------------------------------------- drawing the state

    public void Show(TrayView view)
    {
        _updating = true;
        try
        {
            Draw(view);
        }
        finally
        {
            _updating = false;
        }
    }

    private void Draw(TrayView view)
    {
        if (!view.Reachable || view.Current is not { } r)
        {
            ReceiverPanel.Visibility = Visibility.Collapsed;
            ProblemPanel.Visibility = Visibility.Visible;
            ProblemTitle.Text = !view.Reachable ? view.Problem ?? "Connecting to Denon Remote…" : "No receivers yet";
            ProblemHint.Text = !view.Reachable
                ? "The address can be changed from a right-click on the icon."
                : "Add one in Denon Remote, and it shows up here.";
            RetryButton.Visibility = !view.Reachable && view.Problem is not null ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        ProblemPanel.Visibility = Visibility.Collapsed;
        ReceiverPanel.Visibility = Visibility.Visible;

        // Not while the list is open: replacing its rows would close it under the pointer.
        if (!ReceiverBox.IsDropDownOpen)
        {
            ReceiverBox.ItemsSource = view.Receivers.Select(x => new ReceiverRow(x)).ToList();
            ReceiverBox.SelectedIndex = view.Receivers.ToList().FindIndex(x => x.Id == r.Id);
            ReceiverBox.Visibility = view.Receivers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        var offline = r.Status == ReceiverStatus.NotAnswering;
        OfflinePanel.Visibility = offline ? Visibility.Visible : Visibility.Collapsed;
        Controls.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
        if (offline) return;

        var on = r.MainOn;
        ZonePanel.Visibility = r.Main is null ? Visibility.Collapsed : Visibility.Visible;
        if (r.Main is { } main)
        {
            PowerSwitch.IsChecked = on;
            MuteSwitch.IsChecked = on && main.Mute == true;
            MuteSwitch.IsEnabled = on;
            VolumeSlider.IsEnabled = on;
            // Up to the ceiling set in the app and no further.
            VolumeSlider.Maximum = Math.Max(r.MaxVolume, 1);
            VolumeText.Text = on ? r.VolumeText : "–";

            // Not while it is being dragged: the app's echo of an earlier position
            // would tug the thumb back under the pointer.
            if (main.Volume is { } volume && (DateTime.Now - _slid).TotalSeconds > 1.5)
                VolumeSlider.Value = volume;
        }

        PlayingPanel.Visibility = r.Playing is null ? Visibility.Collapsed : Visibility.Visible;
        PlayingLine.Visibility = r.Main is null ? Visibility.Collapsed : Visibility.Visible;
        if (r.Playing is { } playing)
        {
            TrackTitle.Text = playing.Title ?? "";
            TrackArtist.Text = playing.Artist ?? playing.Album ?? playing.Service ?? "";
            PlayButton.Content = playing.State switch
            {
                "playing" => "",      // pause
                "paused" => "",       // play
                _ => "",        // a receiver that does not say which
            };
            ShowArt(playing.Art);
        }

        var sources = r.Sources?.ToList() ?? [];
        InputPanel.Visibility = r.Main is null || sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (InputList.ItemsSource is not System.Collections.Generic.List<ApiSource> shown || !shown.SequenceEqual(sources))
            InputList.ItemsSource = sources;
        InputList.SelectedItem = sources.FirstOrDefault(s => s.Code == r.Main?.Source);
        InputList.IsEnabled = on;
    }

    /// <summary>The cover, fetched in the background; the note placeholder until it arrives, or when there is none.</summary>
    private void ShowArt(string? path)
    {
        if (path == _artShown) return;
        _artShown = path;
        CoverBrush.ImageSource = null;
        CoverPlaceholder.Visibility = Visibility.Visible;
        if (path is null) return;

        _ = Task.Run(async () =>
        {
            if (await _model.ArtAsync(path) is not { } bytes) return;
            await Dispatcher.BeginInvoke(() =>
            {
                if (_artShown != path) return;
                try
                {
                    CoverBrush.ImageSource = BitmapFrame.Create(
                        new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    CoverPlaceholder.Visibility = Visibility.Collapsed;
                }
                catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException)
                {
                    // Not a picture WPF can read: the placeholder stays.
                }
            });
        });
    }

    // ---------------------------------------------------------------- the controls

    private void RetryClicked(object sender, RoutedEventArgs e) => _model.Retry();

    private void ReceiverChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ReceiverBox.SelectedItem is ReceiverRow row) _model.Select(row.Id);
    }

    private void PowerClicked(object sender, RoutedEventArgs e) => _model.SetPower(PowerSwitch.IsChecked == true);

    private void MuteClicked(object sender, RoutedEventArgs e) => _model.SetMute(MuteSwitch.IsChecked == true);

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        _slid = DateTime.Now;
        _model.SetVolume(VolumeSlider.Value);
        MuteSwitch.IsChecked = false;
        if (_model.View.Current is { } r) VolumeText.Text = r.VolumeText;
    }

    private void TransportClicked(object sender, RoutedEventArgs e) => _model.Transport((string)((Button)sender).Tag);

    private void InputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && InputList.SelectedItem is ApiSource source) _model.SetSource(source.Code);
    }
}
