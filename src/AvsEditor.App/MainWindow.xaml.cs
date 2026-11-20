using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AvsEditor.App.Preview;
using AvsEditor.FrameServer;

namespace AvsEditor.App;

public partial class MainWindow : Window
{
    private readonly PreviewEngine _engine = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DispatcherTimer _reloadDebounce;

    private string? _scriptPath;
    private ScriptInfo? _info;
    private WriteableBitmap? _bitmap;
    private int _currentFrame;
    private bool _suppressTimelineEvent;
    private FileSystemWatcher? _watcher;
    private int _openSequence;

    public MainWindow()
    {
        InitializeComponent();

        _reloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _reloadDebounce.Tick += (_, _) => { _reloadDebounce.Stop(); Reload(); };

        if (Enum.TryParse<PreviewMatrix>(_settings.PreviewMatrix, out var m)) _engine.Matrix = m;
        SyncMatrixMenu();
        VolumeSlider.Value = _settings.Volume;
        AutoReloadItem.IsChecked = _settings.AutoReload;
        RebuildRecentMenu();

        CompositionTarget.Rendering += OnRendering;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += OnClosed;
        Loaded += (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1])) OpenScript(args[1]);
        };
        UpdateTransport();
    }

    // ---- Opening / reloading ------------------------------------------------

    private async void OpenScript(string path, int keepFrame = -1)
    {
        path = Path.GetFullPath(path);
        int seq = ++_openSequence;
        bool sameFile = string.Equals(path, _scriptPath, StringComparison.OrdinalIgnoreCase);
        _scriptPath = path;
        Title = $"{Path.GetFileName(path)} – AvsEditor";
        ShowBusy(sameFile ? "Reloading…" : $"Loading {Path.GetFileName(path)}… (first open may index sources)");
        HideError();
        WatchFile(path);

        try
        {
            var info = await _engine.OpenAsync(path);
            if (seq != _openSequence) return; // superseded by a newer open
            _info = info;
            _settings.AddRecent(path);
            _settings.Save();
            RebuildRecentMenu();

            Placeholder.Visibility = Visibility.Collapsed;
            if (!info.HasVideo)
            {
                PreviewImage.Source = null;
                ShowError("This script has no video.");
            }

            _suppressTimelineEvent = true;
            Timeline.Maximum = Math.Max(0, info.FrameCount - 1);
            Timeline.TickFrequency = Math.Max(1, info.FrameCount / 100.0);
            _suppressTimelineEvent = false;

            int frame = keepFrame >= 0 ? Math.Min(keepFrame, Math.Max(0, info.FrameCount - 1)) : 0;
            Seek(frame);
            StatusText.Text = $"{info.SourceFormat}  •  {info.Fps:0.###} fps ({info.FpsNumerator}/{info.FpsDenominator})" +
                              $"  •  {info.FrameCount} frames ({FormatTime(info.FrameCount)})";
        }
        catch (Exception ex)
        {
            if (seq != _openSequence) return;
            _info = null;
            UpdateTransport();
            Placeholder.Visibility = Visibility.Collapsed;
            ShowError(ex is HostCrashedException ? ex.Message : "Script error:\n\n" + ex.Message);
            StatusText.Text = "Error – fix the script and save (auto-reload) or press F5";
        }
        finally
        {
            if (seq == _openSequence) HideBusy();
        }
    }

    private void Reload()
    {
        if (_scriptPath != null) OpenScript(_scriptPath, _currentFrame);
    }

    private void WatchFile(string path)
    {
        if (_watcher != null && string.Equals(_watcher.Path, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)
            && _watcher.Filter == Path.GetFileName(path))
            return;
        _watcher?.Dispose();
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(ScheduleAutoReload);
        _watcher.Changed += h;
        _watcher.Created += h;
        _watcher.Renamed += (_, _) => Dispatcher.BeginInvoke(ScheduleAutoReload);
        _watcher.EnableRaisingEvents = true;
    }

    private void ScheduleAutoReload()
    {
        if (AutoReloadItem.IsChecked != true) return;
        _reloadDebounce.Stop();
        _reloadDebounce.Start();
    }

    // ---- Navigation ---------------------------------------------------------

    private void Seek(int frame)
    {
        if (_info == null) return;
        bool wasPlaying = _engine.IsPlaying;
        if (wasPlaying) _engine.Stop();
        _currentFrame = Math.Clamp(frame, 0, Math.Max(0, _info.FrameCount - 1));
        _engine.RequestFrame(_currentFrame);
        UpdateTransport();
        if (wasPlaying) _engine.Play(_currentFrame);
    }

    private void Step(int delta) => Seek(_currentFrame + delta);

    private int FramesForSeconds(double s) =>
        _info == null ? 0 : Math.Max(1, (int)Math.Round(s * _info.Fps));

    private void TogglePlay()
    {
        if (_info == null) return;
        if (_engine.IsPlaying)
        {
            _engine.Stop();
            _engine.RequestFrame(_currentFrame);
        }
        else
        {
            if (_currentFrame >= _info.FrameCount - 1) _currentFrame = 0;
            _engine.Volume = (float)VolumeSlider.Value;
            _engine.Play(_currentFrame);
        }
        UpdateTransport();
    }

    // ---- Render loop ----------------------------------------------------------

    private void OnRendering(object? sender, EventArgs e)
    {
        var fatal = _engine.TakeFatalError();
        if (fatal != null)
        {
            StatusText.Text = fatal;
            if (_engine.Info == null) ShowError(fatal);
        }

        var frame = _engine.TakeFrameToShow(out bool ended);
        if (frame != null)
        {
            try { Present(frame); }
            finally { _engine.Recycle(frame); }
        }

        if (ended)
        {
            _engine.Stop();
            if (_info != null) _currentFrame = _info.FrameCount - 1;
            UpdateTransport();
        }

        // Per-frame errors (e.g. a filter failing at a specific frame) while scrubbing.
        if (!_engine.IsPlaying && _info != null)
        {
            var err = _engine.FrameError;
            if (err != null) ShowError($"Error at frame {_currentFrame}:\n\n{err}");
            else if (ErrorPanel.Visibility == Visibility.Visible && ErrorText.Text.StartsWith("Error at frame")) HideError();
        }

        if (_engine.IsPlaying != (PlayButton.Content as string == "⏸")) UpdateTransport();
    }

    private void Present(FrameBuffer frame)
    {
        if (_info == null) return;
        if (_bitmap == null || _bitmap.PixelWidth != _info.Width || _bitmap.PixelHeight != _info.Height)
        {
            _bitmap = new WriteableBitmap(_info.Width, _info.Height, 96, 96, PixelFormats.Bgr32, null);
            PreviewImage.Source = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, _info.Width, _info.Height), frame.Data, _info.FrameStride, 0);

        if (_engine.IsPlaying)
        {
            _currentFrame = frame.Frame;
            UpdateTransport();
        }
    }

    // ---- UI state ---------------------------------------------------------------

    private void UpdateTransport()
    {
        bool has = _info != null;
        PlayButton.Content = _engine.IsPlaying ? "⏸" : "▶";
        if (!has)
        {
            FrameCountText.Text = "";
            TimecodeText.Text = "";
            if (!FrameBox.IsKeyboardFocused) FrameBox.Text = "";
            return;
        }
        _suppressTimelineEvent = true;
        Timeline.Value = _currentFrame;
        _suppressTimelineEvent = false;
        if (!FrameBox.IsKeyboardFocused) FrameBox.Text = _currentFrame.ToString();
        FrameCountText.Text = $"/ {_info!.FrameCount - 1}";
        TimecodeText.Text = $"{FormatTime(_currentFrame)} / {FormatTime(_info.FrameCount)}";
        StatusRight.Text = _info.HasAudio ? $"{_info.AudioRate} Hz, {_info.AudioChannels} ch" : "no audio";
    }

    private string FormatTime(int frame)
    {
        if (_info == null || _info.FpsNumerator == 0) return "";
        var t = TimeSpan.FromSeconds((double)frame * _info.FpsDenominator / _info.FpsNumerator);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.fff") : t.ToString(@"mm\:ss\.fff");
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorPanel.Visibility = Visibility.Collapsed;

    private void ShowBusy(string text)
    {
        BusyText.Text = text;
        BusyPanel.Visibility = Visibility.Visible;
    }

    private void HideBusy() => BusyPanel.Visibility = Visibility.Collapsed;

    private void RebuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var path in _settings.RecentFiles)
        {
            var item = new MenuItem { Header = path.Replace("_", "__") };
            item.Click += (_, _) => OpenScript(path);
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    private void SyncMatrixMenu()
    {
        foreach (MenuItem item in MatrixMenu.Items)
            item.IsChecked = (string)item.Tag == _engine.Matrix.ToString();
    }

    // ---- Event handlers -----------------------------------------------------------

    private void OnOpen(object sender, ExecutedRoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "AviSynth scripts (*.avs;*.avsi)|*.avs;*.avsi|All files (*.*)|*.*",
            InitialDirectory = _scriptPath != null ? Path.GetDirectoryName(_scriptPath) : null,
        };
        if (dlg.ShowDialog(this) == true) OpenScript(dlg.FileName);
    }

    private void OnReload(object sender, RoutedEventArgs e) => Reload();
    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnMatrix(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<PreviewMatrix>(tag, out var m))
        {
            _engine.Matrix = m;
            _settings.PreviewMatrix = tag;
            _settings.Save();
            SyncMatrixMenu();
            Reload();
        }
    }

    private void OnZoomFit(object sender, RoutedEventArgs e)
    {
        bool fit = ZoomFitItem.IsChecked;
        PreviewImage.Stretch = fit ? Stretch.Uniform : Stretch.None;
        var vis = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        PreviewScroller.HorizontalScrollBarVisibility = vis;
        PreviewScroller.VerticalScrollBarVisibility = vis;
    }

    private void OnShortcuts(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Space\tPlay / pause\n" +
        "Left / Right\tPrevious / next frame\n" +
        "Shift+Left / Right\tBack / forward 1 second\n" +
        "Ctrl+Left / Right\tBack / forward 10 seconds\n" +
        "Home / End\tFirst / last frame\n" +
        "Ctrl+G\tGo to frame\n" +
        "F5\tReload script\n" +
        "Ctrl+O\tOpen script",
        "Keyboard shortcuts");

    private void OnFirst(object sender, RoutedEventArgs e) => Seek(0);
    private void OnLast(object sender, RoutedEventArgs e) => Seek(int.MaxValue);
    private void OnPrev(object sender, RoutedEventArgs e) => Step(-1);
    private void OnNext(object sender, RoutedEventArgs e) => Step(1);
    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlay();

    private void OnTimelineChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTimelineEvent) return;
        Seek((int)Math.Round(e.NewValue));
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _engine.Volume = (float)e.NewValue;
        _settings.Volume = e.NewValue;
    }

    private void OnFrameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (int.TryParse(FrameBox.Text.Trim(), out int n)) Seek(n);
            Keyboard.ClearFocus();
            FocusManager.SetFocusedElement(this, this);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            UpdateTransport();
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (FrameBox.IsKeyboardFocused) return;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); break;
            case Key.Left: Step(ctrl ? -FramesForSeconds(10) : shift ? -FramesForSeconds(1) : -1); break;
            case Key.Right: Step(ctrl ? FramesForSeconds(10) : shift ? FramesForSeconds(1) : 1); break;
            case Key.Home: Seek(0); break;
            case Key.End: Seek(int.MaxValue); break;
            case Key.F5: Reload(); break;
            case Key.G when ctrl:
                FrameBox.Focus();
                FrameBox.SelectAll();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            OpenScript(files[0]);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnRendering;
        _settings.AutoReload = AutoReloadItem.IsChecked;
        _settings.Save();
        _watcher?.Dispose();
        _engine.Dispose();
    }
}
