using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace GoBase.Pages.Chat
{
    // Plays a recording from a given second, which the computer's default player cannot be asked to
    // do. One window per asset: citing another second of the same recording moves the one that is open.
    //
    // It plays what Windows' own media pipeline plays (MP4, MP3, WAV, WMV...). For a file it cannot
    // play, such as an Ogg voice note on a computer without that codec, it closes and tells the
    // caller, who opens the file in the default app instead.
    public partial class MediaPlayerWindow : Window
    {
        private static readonly Dictionary<string, MediaPlayerWindow> OpenWindows = new();

        private readonly string _assetId;
        private readonly Action<string> _cannotPlay;
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private TimeSpan _startAt;
        private bool _opened;
        private bool _playing;
        private bool _showingPosition;

        // Where the recording is now; for the caller that wants to know a jump landed.
        public TimeSpan Position => Player.Position;
        public bool IsOpened => _opened;
        public double Volume { get => Player.Volume; set => Player.Volume = value; }

        // True when a window for this asset is open, and it has been moved to that second.
        public static bool TrySeek(string assetId, int seconds)
        {
            if (!OpenWindows.TryGetValue(assetId, out var window))
                return false;
            window.JumpTo(TimeSpan.FromSeconds(seconds));
            window.Activate();
            return true;
        }

        // Opens the file and plays it from that second. cannotPlay gets the reason if the file turns
        // out to be one this player cannot play; the window has closed itself by then.
        public static MediaPlayerWindow ShowAt(
            string assetId, string path, string title, int seconds, Action<string> cannotPlay)
        {
            var window = new MediaPlayerWindow(assetId, title, TimeSpan.FromSeconds(seconds), cannotPlay);
            // Over ArcGIS Pro, not behind it. No owner in a process without a main window.
            var owner = Application.Current?.MainWindow;
            if (owner != null && owner.IsVisible)
                window.Owner = owner;
            else
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            OpenWindows[assetId] = window;
            window.Show();
            window.Player.Source = new Uri(path);
            window.Player.Play();
            window._playing = true;
            return window;
        }

        private MediaPlayerWindow(string assetId, string title, TimeSpan startAt, Action<string> cannotPlay)
        {
            InitializeComponent();
            _assetId = assetId;
            _startAt = startAt;
            _cannotPlay = cannotPlay;
            Title = title;

            _tick.Tick += (_, _) => ShowPosition();
            Closed += (_, _) =>
            {
                _tick.Stop();
                Player.Close();
                if (OpenWindows.TryGetValue(_assetId, out var current) && ReferenceEquals(current, this))
                    OpenWindows.Remove(_assetId);
            };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Space)
                    OnPlayPause(this, null);
                else if (e.Key == Key.Escape)
                    Close();
            };
        }

        private void JumpTo(TimeSpan position)
        {
            _startAt = position;
            if (!_opened)
                return; // OnOpened goes there.
            Player.Position = position;
            if (!_playing)
                OnPlayPause(this, null);
            ShowPosition();
        }

        private void OnOpened(object sender, RoutedEventArgs e)
        {
            _opened = true;
            AudioOnly.Visibility = Player.HasVideo ? Visibility.Collapsed : Visibility.Visible;
            if (Player.NaturalDuration.HasTimeSpan)
                Seek.Maximum = Math.Max(1, Player.NaturalDuration.TimeSpan.TotalSeconds);
            Player.Position = _startAt;
            _tick.Start();
            ShowPosition();
        }

        private void OnFailed(object sender, ExceptionRoutedEventArgs e)
        {
            var reason = e.ErrorException?.Message ?? "the file could not be played";
            Close();
            _cannotPlay?.Invoke(reason);
        }

        private void OnEnded(object sender, RoutedEventArgs e)
        {
            Player.Pause();
            _playing = false;
            PlayPause.Content = "▶";
        }

        private void OnPlayPause(object sender, RoutedEventArgs e)
        {
            if (_playing)
                Player.Pause();
            else
                Player.Play();
            _playing = !_playing;
            PlayPause.Content = _playing ? "❚❚" : "▶";
        }

        // The slider moved. Only a move by hand moves the recording; ShowPosition's own are ignored.
        private void OnSeek(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_showingPosition || !_opened)
                return;
            Player.Position = TimeSpan.FromSeconds(e.NewValue);
            Clock.Text = ClockText(Player.Position);
        }

        private void ShowPosition()
        {
            _showingPosition = true;
            Seek.Value = Player.Position.TotalSeconds;
            _showingPosition = false;
            Clock.Text = ClockText(Player.Position);
        }

        private string ClockText(TimeSpan position) =>
            Player.NaturalDuration.HasTimeSpan
                ? $"{Stamp(position)} / {Stamp(Player.NaturalDuration.TimeSpan)}"
                : Stamp(position);

        // "0:11", "12:05", "1:02:05".
        public static string Stamp(TimeSpan time) =>
            time.TotalHours >= 1
                ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
                : $"{time.Minutes}:{time.Seconds:00}";
    }
}
