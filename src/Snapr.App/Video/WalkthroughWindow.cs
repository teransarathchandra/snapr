using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Snapr.App.Rendering;
using Snapr.App.Services;
using Snapr.Core;
using Snapr.Core.Recording;
using Snapr.Core.Video;
using Snapr.App.Platform;

namespace Snapr.App.Video;

/// <summary>Turns the chosen pictures into one video, a few seconds each, with optional voice clips (round 3 §2 to §5).</summary>
public sealed class WalkthroughWindow : Window
{
    sealed class Row(int id, string path)
    {
        public int Id { get; } = id;
        public string Path { get; } = path;
        public double Seconds = Walkthrough.DefaultSeconds;
        public string? Clip;
        public double ClipSeconds;
        public int ClipCount;
        public Border Panel = null!;
        public TextBlock Step = null!, Info = null!;
        public TextBox Duration = null!;
        public Button Rec = null!, Play = null!, Delete = null!, Up = null!, Down = null!;
    }

    readonly AppController _app;
    readonly string _ffmpeg;
    readonly Action _onCreated;
    readonly List<Row> _rows = [];
    readonly StackPanel _list = new();
    readonly ScrollViewer _scroll;
    readonly CheckBox _crossfade = new() { Content = "Crossfade between steps", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBlock _total = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock _micLine = new() { Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    readonly Button _cancel = new() { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _create = new() { Content = "Create video", MinWidth = 100, IsDefault = true };
    readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Width = 200, Height = 12, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _stopExport = new() { Content = "Cancel", Visibility = Visibility.Collapsed, MinWidth = 80 };
    readonly DispatcherTimer _recTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Stopwatch _recWatch = new();
    readonly ClipPlayer _player = new();
    readonly VoiceClipRecorder? _recorder;
    readonly string _temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Walkthrough.TempPrefix + Guid.NewGuid().ToString("N"));

    Row? _recRow, _playRow;
    CancellationTokenSource? _cts;
    bool _done, _closeRequested;

    public WalkthroughWindow(AppController app, string ffmpeg, IReadOnlyList<LibraryItem> pictures, int skippedVideos, int skippedUnreadable, Action onCreated)
    {
        DarkTitleBar.Attach(this);
        _app = app;
        _ffmpeg = ffmpeg;
        _onCreated = onCreated;
        Title = "Make video";
        Style = (Style)Application.Current.FindResource("SnaprWindow");
        Width = 640;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var secondary = (Brush)Application.Current.FindResource("TextSecondaryBrush");
        _micLine.Foreground = secondary;
        _create.Style = (Style)Application.Current.FindResource("AccentButton");

        try { _recorder = new VoiceClipRecorder(app.Settings.MicDeviceId); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Write("Make video: no microphone", ex);
        }
        _micLine.Text = _recorder is null || _recorder.Unavailable ? "No microphone found. Voice clips are off."
            : _recorder.Fallback ? $"Mic: {_recorder.MicName} (chosen mic not found)"
            : $"Mic: {_recorder.MicName}";

        var n = 0;
        foreach (var p in pictures) _rows.Add(Build(new Row(++n, p.Path)));
        Rebuild();

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var skipped = new List<string>();
        if (skippedVideos > 0) skipped.Add(skippedVideos == 1 ? "1 video skipped" : $"{skippedVideos} videos skipped");
        if (skippedUnreadable > 0) skipped.Add(skippedUnreadable == 1 ? "1 file skipped" : $"{skippedUnreadable} files skipped");
        if (skipped.Count > 0)
            bottom.Children.Add(new TextBlock { Text = string.Join(" · ", skipped), Foreground = secondary, TextWrapping = TextWrapping.Wrap });
        bottom.Children.Add(_crossfade);
        bottom.Children.Add(_total);
        bottom.Children.Add(_micLine);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_progress);
        buttons.Children.Add(_stopExport);
        buttons.Children.Add(_cancel);
        buttons.Children.Add(_create);
        bottom.Children.Add(buttons);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(_scroll);
        Content = root;

        _crossfade.Click += (_, _) => UpdateTotal();
        _cancel.Click += (_, _) => Close();
        _create.Click += async (_, _) => await CreateAsync();
        _stopExport.Click += (_, _) => _cts?.Cancel();
        _recTimer.Tick += (_, _) =>
        {
            if (_recRow is { } r) r.Info.Text = $"Recording {_recWatch.Elapsed.TotalSeconds:0.0} s";
        };
        _player.Ended += () =>
        {
            // Play() raises Ended for the previous clip before starting the next, so reset only the row that was playing.
            var r = _playRow;
            _playRow = null;
            if (r is not null) r.Play.Content = "▶";
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _recTimer.Stop();
            _player.Dispose();
            try { _recorder?.Dispose(); }
            catch (Exception ex) { Log.Write("Make video: couldn't stop the microphone", ex); }
            try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("Make video: couldn't delete the temp folder", ex); }
        };
        UpdateTotal();
        _ = LoadThumbnailsAsync();
    }

    public bool Exporting => _cts is not null;

    void OnClosing(object? sender, CancelEventArgs e)
    {
        _closeRequested = false;
        if (_cts is not null)
        {
            // Wait for the export to end (its cleanup runs first), then Close again.
            e.Cancel = true;
            _closeRequested = true;
            _cts.Cancel();
            return;
        }
        if (_done) return;
        StopAll();
        if (_rows.Any(r => r.Clip is not null)
            && MessageBox.Show(this, "Discard the recorded voice clips?", "Make video", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            e.Cancel = true;
    }

    Row Build(Row r)
    {
        r.Step = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 56 };
        r.Info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("TextSecondaryBrush"), Margin = new Thickness(8, 0, 0, 0) };
        r.Duration = new TextBox { Text = r.Seconds.ToString("0.0", CultureInfo.CurrentCulture), Width = 52, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Seconds on screen (1 to 60)" };
        System.Windows.Automation.AutomationProperties.SetName(r.Duration, "Seconds");
        r.Rec = Small("● Rec", "Record a voice clip for this step", 62);
        r.Play = Small("▶", "Play the clip", 32);
        r.Delete = Small("×", "Delete the clip", 32);
        r.Up = Small("↑", "Move up", 32);
        r.Down = Small("↓", "Move down", 32);
        r.Rec.IsEnabled = _recorder is { Unavailable: false };
        r.Play.IsEnabled = r.Delete.IsEnabled = false;

        r.Duration.TextChanged += (_, _) =>
        {
            if (TryParseSeconds(r.Duration.Text, out var v))
            {
                r.Seconds = v;
                UpdateTotal();
            }
        };
        r.Duration.LostFocus += (_, _) => r.Duration.Text = r.Seconds.ToString("0.0", CultureInfo.CurrentCulture);
        r.Rec.Click += (_, _) => { if (_recRow == r) StopRecording(); else StartRecording(r); };
        r.Play.Click += (_, _) => TogglePlay(r);
        r.Delete.Click += (_, _) => DeleteClip(r);
        r.Up.Click += (_, _) => Move(r, -1);
        r.Down.Click += (_, _) => Move(r, 1);

        var image = new Image { Width = 96, Height = 60, Stretch = Stretch.Uniform };
        r.Panel = new Border
        {
            Background = (Brush)Application.Current.FindResource("ControlBrush"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 6),
            Tag = image,
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        foreach (var c in new UIElement[] { r.Step, r.Duration, new TextBlock { Text = "s", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) }, r.Rec, r.Play, r.Delete, r.Up, r.Down })
        {
            if (c is Button b) b.Margin = new Thickness(0, 0, 6, 0);
            line.Children.Add(c);
        }
        var text = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(line);
        text.Children.Add(r.Info);
        r.Info.Margin = new Thickness(10, 4, 0, 0);
        var grid = new StackPanel { Orientation = Orientation.Horizontal };
        grid.Children.Add(new Border { Width = 96, Height = 60, Background = (Brush)Application.Current.FindResource("CanvasBrush"), Child = image });
        grid.Children.Add(text);
        r.Panel.Child = grid;
        return r;
    }

    static Button Small(string content, string tip, double width) => new() { Content = content, ToolTip = tip, MinWidth = width, Padding = new Thickness(4, 2, 4, 2) };

    static bool TryParseSeconds(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v >= Walkthrough.MinSeconds && v <= Walkthrough.MaxSeconds)
        {
            value = Math.Round(v, 1);
            return value >= Walkthrough.MinSeconds;
        }
        value = 0;
        return false;
    }

    void Rebuild()
    {
        _list.Children.Clear();
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            r.Step.Text = $"Step {i + 1}";
            r.Up.IsEnabled = i > 0;
            r.Down.IsEnabled = i < _rows.Count - 1;
            _list.Children.Add(r.Panel);
        }
    }

    void Move(Row r, int by)
    {
        var i = _rows.IndexOf(r);
        var j = i + by;
        if (j < 0 || j >= _rows.Count) return;
        (_rows[i], _rows[j]) = (_rows[j], _rows[i]);
        Rebuild();
        UpdateTotal();
    }

    async Task LoadThumbnailsAsync()
    {
        foreach (var r in _rows.ToArray())
        {
            try
            {
                var image = await Task.Run(() =>
                {
                    var src = ImageIo.DecodePng(SnaprFile.ReadThumbnail(r.Path));
                    src.Freeze();
                    return src;
                });
                if (!IsLoaded && !IsVisible) return;
                ((Image)r.Panel.Tag).Source = image;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
            {
                // leave the placeholder
            }
        }
    }

    IReadOnlyList<WalkStep> Steps() => _rows.Select(r => new WalkStep("", r.Seconds, r.Clip, r.ClipSeconds)).ToArray();

    /// <summary>The total is rounded up to whole seconds.</summary>
    void UpdateTotal()
    {
        var secs = (int)Math.Ceiling(Walkthrough.Timing(Steps(), _crossfade.IsChecked == true).Total - 1e-9);
        _total.Text = $"{_rows.Count} steps · total {secs / 60}:{secs % 60:00}";
    }

    void UpdateClipUi(Row r)
    {
        r.Play.IsEnabled = r.Delete.IsEnabled = r.Clip is not null;
        r.Info.Text = r.Clip is null ? "" : $"Clip {r.ClipSeconds:0.0} s";
        UpdateTotal();
    }

    void StopAll()
    {
        _player.Stop();
        StopRecording();
    }

    void StartRecording(Row r)
    {
        if (_recorder is null) return;
        StopAll();
        var path = System.IO.Path.Combine(_temp, $"clip-{r.Id}-{++r.ClipCount}.wav");
        try
        {
            Directory.CreateDirectory(_temp);
            _recorder.Start(path);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            Log.Write("Make video: couldn't start recording", ex);
            try { File.Delete(path); }
            catch (Exception d) when (d is IOException or UnauthorizedAccessException) { Log.Write($"Could not delete {path}", d); }
            var why = ex is UnauthorizedAccessException ? "Windows is blocking microphone access. Turn it on in Settings > Privacy > Microphone." : ex.Message;
            MessageBox.Show(this, $"Snapr couldn't start recording.\n\n{why}", "Make video", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _recRow = r;
        _recWatch.Restart();
        _recTimer.Start();
        r.Rec.Content = "■ Stop";
        r.Info.Text = "Recording 0.0 s";
    }

    void StopRecording()
    {
        if (_recRow is not { } r) return;
        _recRow = null;
        _recTimer.Stop();
        r.Rec.Content = "● Rec";
        double? length = null;
        try { length = _recorder?.Stop(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write("Make video: couldn't stop recording", ex);
        }
        if (length is { } seconds)
        {
            var path = System.IO.Path.Combine(_temp, $"clip-{r.Id}-{r.ClipCount}.wav");
            DeleteFile(r.Clip);
            r.Clip = path;
            r.ClipSeconds = seconds;
        }
        UpdateClipUi(r);
    }

    void TogglePlay(Row r)
    {
        if (_playRow == r)
        {
            _player.Stop();
            return;
        }
        StopAll();
        if (r.Clip is null) return;
        try { _player.Play(r.Clip); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or FormatException or NAudio.MmException)
        {
            Log.Write("Make video: couldn't play the clip", ex);
            MessageBox.Show(this, "Snapr couldn't play this clip.", "Make video", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _playRow = r;
        r.Play.Content = "■";
    }

    void DeleteClip(Row r)
    {
        if (_playRow == r) _player.Stop();
        DeleteFile(r.Clip);
        r.Clip = null;
        r.ClipSeconds = 0;
        UpdateClipUi(r);
    }

    static void DeleteFile(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Could not delete {path}", ex); }
    }

    void SetBusy(bool busy)
    {
        _scroll.IsEnabled = _crossfade.IsEnabled = !busy;
        _create.Visibility = _cancel.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        _progress.Visibility = _stopExport.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _progress.Value = 0;
    }

    /// <summary>Rendering needs an STA thread; one dedicated thread does every still, and its dispatcher (WPF may create one) is shut down after.</summary>
    static Task RenderStillsAsync((string Path, string Png)[] stills, CancellationToken ct)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var (capture, png) in stills)
                {
                    ct.ThrowIfCancellationRequested();
                    WalkthroughStills.Write(capture, png);
                }
                done.SetResult();
            }
            catch (OperationCanceledException) { done.SetCanceled(ct); }
            catch (Exception ex) { done.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    async Task CreateAsync()
    {
        StopAll();
        var crossfade = _crossfade.IsChecked == true;
        var rows = _rows.ToArray();
        var clips = rows.Select(r => (r.Clip, r.ClipSeconds, r.Seconds)).ToArray();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        var succeeded = false;
        string output = "";
        try
        {
            Directory.CreateDirectory(_temp);
            var stills = rows.Select(r => (r.Path, Png: System.IO.Path.Combine(_temp, $"still-{r.Id}.png"))).ToArray();
            await RenderStillsAsync(stills, ct);
            var steps = stills.Select((s, i) => new WalkStep(s.Png, clips[i].Seconds, clips[i].Clip, clips[i].ClipSeconds)).ToArray();
            var timing = Walkthrough.Timing(steps, crossfade);
            output = CapturePaths.NewWalkthroughPath(CapturePaths.VideosRoot, DateTime.Now);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output)!);
            await VideoService.ExportAsync(_ffmpeg, part => Walkthrough.Args(steps, crossfade, part), output, timing.Total,
                new Progress<double>(v => _progress.Value = v), ct);
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is VideoExportException or IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception
            or NotSupportedException or System.Text.Json.JsonException or FileFormatException or FormatException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            Log.Write("Make video: export failed", ex);
            if (!_closeRequested) MessageBox.Show(this, ex.Message, "Make video", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }
        if (succeeded)
        {
            _done = true;
            Close();   // no confirm; Closed deletes the temp folder and clips
            _app.ShowVideoEditor(output);
            _onCreated();
        }
        else if (_closeRequested) Close();
    }
}
