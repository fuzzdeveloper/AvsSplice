using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AvsEditor.App.Preview;
using AvsEditor.FrameServer;

namespace AvsEditor.App.Controls;

/// <summary>Video preview + transport bound to a <see cref="PreviewEngine"/> (one host process).</summary>
public partial class PreviewPanel : UserControl
{
    private readonly PreviewEngine _engine = new();
    private ScriptInfo? _info;
    private WriteableBitmap? _bitmap;
    private int _currentFrame;
    private bool _suppressScrub;
    private int _openSequence;
    private int? _markIn, _markOut;

    public PreviewPanel()
    {
        InitializeComponent();
        CompositionTarget.Rendering += OnRendering;
        UpdateTransport();
    }

    /// <summary>Raised whenever the displayed/current frame changes (seek or playback).</summary>
    public event Action<int>? FrameChanged;
    /// <summary>Raised when the volume slider moves.</summary>
    public event Action<double>? VolumeChanged;

    public ScriptInfo? Info => _info;
    public int CurrentFrame => _currentFrame;
    public bool IsPlaying => _engine.IsPlaying;

    public PreviewMatrix Matrix { get => _engine.Matrix; set => _engine.Matrix = value; }

    public double Volume
    {
        get => VolumeSlider.Value;
        set => VolumeSlider.Value = value;
    }

    public string Badge
    {
        get => ModeBadge.Text;
        set
        {
            ModeBadge.Text = value;
            ModeBadge.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public bool ZoomFit
    {
        get => PreviewImage.Stretch == Stretch.Uniform;
        set
        {
            PreviewImage.Stretch = value ? Stretch.Uniform : Stretch.None;
            var vis = value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            Scroller.HorizontalScrollBarVisibility = vis;
            Scroller.VerticalScrollBarVisibility = vis;
        }
    }

    // ---- Opening ----------------------------------------------------------------

    /// <summary>Opens a script. Returns null on success, otherwise the error message (also shown in the panel).</summary>
    public async Task<string?> OpenAsync(string path, int keepFrame, string busyText, bool clearPrevious = false, string? pictureNote = null)
    {
        int seq = ++_openSequence;
        if (clearPrevious)
        {
            _info = null;
            PreviewImage.Source = null;
            _bitmap = null;
            UpdateTransport();
            UpdateMarks();
        }
        ShowBusy(busyText);
        HideError();
        Placeholder.Visibility = Visibility.Collapsed;
        try
        {
            var info = await _engine.OpenAsync(path);
            if (seq != _openSequence) return null; // superseded
            _info = info;
            if (!info.HasVideo)
            {
                PreviewImage.Source = null;
                ShowError("This script has no video.");
            }
            else if (pictureNote != null)
            {
                Placeholder.Text = pictureNote;
                Placeholder.Visibility = Visibility.Visible;
            }
            _suppressScrub = true;
            Scrubber.Maximum = Math.Max(0, info.FrameCount - 1);
            _suppressScrub = false;
            UpdateMarks();
            Seek(keepFrame >= 0 ? Math.Min(keepFrame, Math.Max(0, info.FrameCount - 1)) : 0);
            return null;
        }
        catch (Exception ex)
        {
            if (seq != _openSequence) return null;
            _info = null;
            PreviewImage.Source = null;
            _bitmap = null;
            UpdateTransport();
            string msg = ex is HostCrashedException ? ex.Message : "Script error:\n\n" + ex.Message;
            ShowError(msg);
            return msg;
        }
        finally
        {
            if (seq == _openSequence) HideBusy();
        }
    }

    /// <summary>Clears the picture and shows a message instead.</summary>
    public void ShowPlaceholder(string text)
    {
        ++_openSequence;
        _engine.Close();
        _info = null;
        PreviewImage.Source = null;
        _bitmap = null;
        HideError();
        HideBusy();
        Placeholder.Text = text;
        Placeholder.Visibility = Visibility.Visible;
        UpdateTransport();
    }

    public void Shutdown()
    {
        CompositionTarget.Rendering -= OnRendering;
        _engine.Dispose();
    }

    // ---- In/out marks ---------------------------------------------------------------

    public void SetMarks(int? markIn, int? markOut)
    {
        _markIn = markIn;
        _markOut = markOut;
        UpdateMarks();
    }

    private void UpdateMarks()
    {
        if (_info == null || (_markIn == null && _markOut == null) || Scrubber.ActualWidth <= 0)
        {
            MarkRect.Visibility = Visibility.Collapsed;
            return;
        }
        int last = Math.Max(1, _info.FrameCount - 1);
        int a = Math.Clamp(_markIn ?? 0, 0, last), b = Math.Clamp(_markOut ?? last, 0, last);
        if (b < a) (a, b) = (b, a);
        // The slider thumb travels across the width minus the thumb (~11 px).
        const double thumb = 11;
        double w = Scrubber.ActualWidth - thumb;
        double x0 = thumb / 2 + w * a / last, x1 = thumb / 2 + w * b / last;
        Canvas.SetLeft(MarkRect, x0);
        Canvas.SetTop(MarkRect, Scrubber.ActualHeight / 2 - 3);
        MarkRect.Width = Math.Max(2, x1 - x0);
        MarkRect.Visibility = Visibility.Visible;
    }

    private void OnScrubberSizeChanged(object sender, SizeChangedEventArgs e) => UpdateMarks();

    // ---- Navigation -------------------------------------------------------------------

    public void Seek(int frame)
    {
        if (_info == null) return;
        bool wasPlaying = _engine.IsPlaying;
        if (wasPlaying) _engine.Stop();
        _currentFrame = Math.Clamp(frame, 0, Math.Max(0, _info.FrameCount - 1));
        _engine.RequestFrame(_currentFrame);
        UpdateTransport();
        FrameChanged?.Invoke(_currentFrame);
        if (wasPlaying) _engine.Play(_currentFrame);
    }

    public void Step(int delta) => Seek(_currentFrame + delta);

    public void Stop()
    {
        if (!_engine.IsPlaying) return;
        _engine.Stop();
        _engine.RequestFrame(_currentFrame);
        UpdateTransport();
    }

    public void TogglePlay()
    {
        if (_info == null) return;
        if (_engine.IsPlaying)
        {
            Stop();
        }
        else
        {
            if (_currentFrame >= _info.FrameCount - 1) _currentFrame = 0;
            _engine.Volume = (float)VolumeSlider.Value;
            _engine.Play(_currentFrame);
        }
        UpdateTransport();
    }

    private int FramesForSeconds(double s) => _info == null ? 0 : Math.Max(1, (int)Math.Round(s * _info.Fps));

    /// <summary>Handles transport keys. Returns true if handled.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (FrameBox.IsKeyboardFocused) return false;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); return true;
            case Key.Left: Step(ctrl ? -FramesForSeconds(10) : shift ? -FramesForSeconds(1) : -1); return true;
            case Key.Right: Step(ctrl ? FramesForSeconds(10) : shift ? FramesForSeconds(1) : 1); return true;
            case Key.Home: Seek(0); return true;
            case Key.End: Seek(int.MaxValue); return true;
            case Key.G when ctrl:
                FrameBox.Focus();
                FrameBox.SelectAll();
                return true;
        }
        return false;
    }

    // ---- Render loop ---------------------------------------------------------------------

    private void OnRendering(object? sender, EventArgs e)
    {
        var fatal = _engine.TakeFatalError();
        if (fatal != null && _info != null) ShowError(fatal);

        var frame = _engine.TakeFrameToShow(out bool ended);
        if (frame != null)
        {
            try { Present(frame); }
            finally { _engine.Presented(frame); }
        }

        if (ended)
        {
            _engine.Stop();
            if (_info != null) _currentFrame = _info.FrameCount - 1;
            // Keep the last frame on screen (otherwise the idle worker re-serves an older request).
            _engine.RequestFrame(_currentFrame);
            UpdateTransport();
            FrameChanged?.Invoke(_currentFrame);
        }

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
        }
        if (PreviewImage.Source != _bitmap) PreviewImage.Source = _bitmap;
        _bitmap.WritePixels(new Int32Rect(0, 0, _info.Width, _info.Height), frame.Data, _info.FrameStride, 0);

        if (_engine.IsPlaying && frame.Frame != _currentFrame)
        {
            _currentFrame = frame.Frame;
            UpdateTransport();
            FrameChanged?.Invoke(_currentFrame);
        }
    }

    // ---- UI state ---------------------------------------------------------------------------

    private void UpdateTransport()
    {
        PlayButton.Content = _engine.IsPlaying ? "⏸" : "▶";
        if (_info == null)
        {
            FrameCountText.Text = "";
            TimecodeText.Text = "";
            if (!FrameBox.IsKeyboardFocused) FrameBox.Text = "";
            _suppressScrub = true;
            Scrubber.Maximum = 0;
            _suppressScrub = false;
            MarkRect.Visibility = Visibility.Collapsed;
            return;
        }
        _suppressScrub = true;
        Scrubber.Value = _currentFrame;
        _suppressScrub = false;
        if (!FrameBox.IsKeyboardFocused) FrameBox.Text = _currentFrame.ToString();
        FrameCountText.Text = $"/ {_info.FrameCount - 1}";
        TimecodeText.Text = $"{FormatTime(_currentFrame)} / {FormatTime(_info.FrameCount)}";
    }

    public string FormatTime(int frame)
    {
        if (_info == null || _info.FpsNumerator == 0) return "";
        return Timecode.Format((double)frame * _info.FpsDenominator / _info.FpsNumerator);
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

    // ---- Event handlers ------------------------------------------------------------------------

    private void OnFirst(object sender, RoutedEventArgs e) => Seek(0);
    private void OnLast(object sender, RoutedEventArgs e) => Seek(int.MaxValue);
    private void OnPrev(object sender, RoutedEventArgs e) => Step(-1);
    private void OnNext(object sender, RoutedEventArgs e) => Step(1);
    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlay();

    private void OnScrubberChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressScrub) return;
        Seek((int)Math.Round(e.NewValue));
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _engine.Volume = (float)e.NewValue;
        VolumeChanged?.Invoke(e.NewValue);
    }

    private void OnFrameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (int.TryParse(FrameBox.Text.Trim(), out int n)) Seek(n);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            UpdateTransport();
            e.Handled = true;
        }
    }
}

public static class Timecode
{
    public static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.fff") : t.ToString(@"mm\:ss\.fff");
    }
}
