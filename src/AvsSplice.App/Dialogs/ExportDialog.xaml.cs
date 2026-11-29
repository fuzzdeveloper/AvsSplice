using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.Core.Export;

namespace AvsSplice.App.Dialogs;

/// <summary>The timeline to export (script generated on demand).</summary>
internal sealed record ExportSource(Func<(string? ScriptPath, string? Error)> PrepareScript, double DurationSeconds, string DefaultOutput);

public partial class ExportDialog : Window
{
    private readonly AppSettings _settings;
    private readonly bool _simpleMode;
    private readonly ExportSource _timeline;
    private readonly string _tempDir;
    private CancellationTokenSource? _cts;
    private string? _outputPath;
    private readonly Stopwatch _clock = new();

    internal ExportDialog(AppSettings settings, ExportSource timeline, string tempDir)
    {
        InitializeComponent();
        _settings = settings;
        _simpleMode = settings.SimpleMode == true;
        if (_simpleMode)
            foreach (var element in new UIElement[] { TuneLabel, TunePanel, AudioLabel, AudioPanel })
                element.Visibility = Visibility.Collapsed;
        _timeline = timeline;
        _tempDir = tempDir;
        OutputBox.Text = timeline.DefaultOutput;

        var s = settings.Export;
        foreach (var p in ExportSettings.Presets) PresetBox.Items.Add(p);
        foreach (var t in ExportSettings.Tunes) TuneBox.Items.Add(t.Length == 0 ? "(no tune)" : t);
        PresetBox.SelectedItem = s.Preset;
        TuneBox.SelectedItem = s.Tune.Length == 0 ? "(no tune)" : s.Tune;
        CrfSlider.Value = s.Crf;
        QaacBox.Text = s.QaacTvbr.ToString(CultureInfo.InvariantCulture);
        AacBox.Text = s.AacBitrateKbps.ToString(CultureInfo.InvariantCulture);
        FdkBox.Text = s.FdkVbr.ToString(CultureInfo.InvariantCulture);

        string? ffmpeg = Tools.Ffmpeg;
        bool haveQaac = !_simpleMode && Tools.Qaac != null;
        bool haveFdk = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, "libfdk_aac");
        AudioQaac.IsEnabled = haveQaac;
        AudioFdk.IsEnabled = haveFdk;

        // Keep an explicit saved choice if it is available; otherwise prefer qaac, then FDK, then native.
        RadioButton chosen = _simpleMode ? AudioFfmpeg : s.Audio switch
        {
            AudioEncoder.Qaac when haveQaac => AudioQaac,
            AudioEncoder.FdkAac when haveFdk => AudioFdk,
            AudioEncoder.FfmpegAac when ffmpeg != null => AudioFfmpeg,
            _ => haveQaac ? AudioQaac : haveFdk ? AudioFdk : AudioFfmpeg,
        };
        chosen.IsChecked = true;
        UpdateCrfHint();
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetHint == null) return;
        PresetHint.Text = (PresetBox.SelectedItem as string) switch
        {
            "ultrafast" => "fastest encoding, much larger files",
            "superfast" => "very quick encoding, larger files",
            "veryfast" => "quick encoding, larger files",
            "faster" => "faster encoding, somewhat larger files",
            "fast" => "a little faster, slightly larger files",
            "medium" => "balanced encoding speed and file size",
            "slow" => "slower encoding, smaller files",
            "slower" => "much slower encoding, smaller files",
            "veryslow" => "very slow encoding, small file-size reductions",
            "placebo" => "extremely slow, negligible size reduction over veryslow",
            _ => "",
        };
    }

    private void OnTuneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TuneHint == null) return;
        TuneHint.Text = (TuneBox.SelectedItem as string) switch
        {
            "(no tune)" => "general-purpose settings for most videos",
            "film" => "for clean/high quality input files, preserves fine detail",
            "animation" => "for cartoons with flat colours and outlines",
            "grain" => "preserves film grain, usually larger files",
            "stillimage" => "for slideshows and mostly static pictures",
            "fastdecode" => "easier playback decoding, less compression",
            "zerolatency" => "minimizes encoding delay, less compression",
            _ => "",
        };
    }

    private void OnCrfChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateCrfHint();

    private void UpdateCrfHint()
    {
        if (CrfValue == null) return;
        int crf = (int)CrfSlider.Value;
        CrfValue.Text = crf.ToString(CultureInfo.InvariantCulture);
        CrfHint.Text = crf switch
        {
            <= 18 => "visually lossless, large file",
            <= 22 => "high quality",
            <= 26 => "good quality",
            <= 30 => "smaller file, visible loss",
            _ => "small file, low quality",
        };
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "MP4 video (*.mp4)|*.mp4",
            FileName = Path.GetFileName(OutputBox.Text),
            InitialDirectory = Path.GetDirectoryName(OutputBox.Text),
        };
        if (dlg.ShowDialog(this) == true) OutputBox.Text = dlg.FileName;
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        string? ffmpeg = Tools.Ffmpeg;
        if (ffmpeg == null) { ErrorText.Text = "ffmpeg.exe was not found. Set it in File → Options."; return; }

        var s = new ExportSettings
        {
            OutputPath = OutputBox.Text.Trim().Trim('"'),
            Crf = (int)CrfSlider.Value,
            Preset = (string)PresetBox.SelectedItem,
            Tune = _simpleMode || TuneBox.SelectedIndex <= 0 ? "" : (string)TuneBox.SelectedItem,
            Audio = _simpleMode ? AudioEncoder.FfmpegAac : AudioFdk.IsChecked == true ? AudioEncoder.FdkAac
                : AudioQaac.IsChecked == true ? AudioEncoder.Qaac
                : AudioEncoder.FfmpegAac,
        };
        if (!_simpleMode)
        {
            if (!int.TryParse(FdkBox.Text, out int fdkVbr) || fdkVbr is < 1 or > 5) { ErrorText.Text = "FDK AAC VBR must be 1–5."; return; }
            if (!int.TryParse(QaacBox.Text, out int q) || q is < 0 or > 127) { ErrorText.Text = "qaac quality must be 0–127."; return; }
            if (!int.TryParse(AacBox.Text, out int kbps) || kbps is < 32 or > 512) { ErrorText.Text = "AAC bitrate must be 32–512 kbps."; return; }
            s.FdkVbr = fdkVbr;
            s.QaacTvbr = q;
            s.AacBitrateKbps = kbps;
        }
        else s.AacBitrateKbps = Math.Clamp(_settings.Export.AacBitrateKbps, 32, 512);
        if (s.OutputPath.Length == 0 || !Path.IsPathRooted(s.OutputPath)) { ErrorText.Text = "Choose where to save the video."; return; }
        if (!s.OutputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) s.OutputPath += ".mp4";
        if (File.Exists(s.OutputPath) &&
            MessageBox.Show(this, $"{Path.GetFileName(s.OutputPath)} already exists. Replace it?", "Export",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var (script, error) = _timeline.PrepareScript();
        if (script == null) { ErrorText.Text = error ?? "Nothing to export."; return; }

        // Remember choices (not the output path).
        var keep = s.Clone();
        if (_simpleMode)
        {
            // Simple exports use no tune + native AAC without replacing advanced preferences.
            keep.Tune = _settings.Export.Tune;
            keep.Audio = _settings.Export.Audio;
            keep.QaacTvbr = _settings.Export.QaacTvbr;
            keep.FdkVbr = _settings.Export.FdkVbr;
        }
        keep.OutputPath = "";
        _settings.Export = keep;
        _settings.Save();

        IReadOnlyList<ExportStep> steps;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(s.OutputPath)!);
            steps = ExportPlan.Build(s, script, _tempDir, ffmpeg, Tools.Qaac);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            TryDelete(script);
            return;
        }

        SetRunning(true);
        _cts = new CancellationTokenSource();
        _clock.Restart();
        LogBox.Clear();
        var runner = new ExportRunner();
        runner.Progress += (f, step) => Dispatcher.BeginInvoke(() => ShowProgress(f, step));
        runner.LogLine += line => Dispatcher.BeginInvoke(() => AppendLog(line));
        try
        {
            await runner.RunAsync(steps, _timeline.DurationSeconds, _cts.Token);
            _outputPath = s.OutputPath;
            StepText.Text = $"Finished in {FormatSpan(_clock.Elapsed)} – {Path.GetFileName(s.OutputPath)} ({new FileInfo(s.OutputPath).Length / 1048576.0:0.0} MB)";
            EtaText.Text = "";
            DonePanel.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            StepText.Text = "Cancelled.";
            TryDelete(s.OutputPath);
        }
        catch (ExportFailedException ex)
        {
            StepText.Text = "Export failed.";
            ErrorText.Text = ex.Message + "\n" + LastLines(ex.Log, 6);
            LogExpander.IsExpanded = true;
            TryDelete(s.OutputPath);
        }
        finally
        {
            TryDelete(script);
            foreach (var f in ExportPlan.TempFiles(_tempDir)) TryDelete(f);
            _cts.Dispose();
            _cts = null;
            SetRunning(false);
        }
    }

    private void SetRunning(bool running)
    {
        SettingsPanel.IsEnabled = !running;
        ProgressPanel.Visibility = Visibility.Visible;
        ExportButton.IsEnabled = !running;
        CloseButton.Content = running ? "Cancel" : "Close";
        if (running)
        {
            DonePanel.Visibility = Visibility.Collapsed;
            Progress.Value = 0;
        }
    }

    private void ShowProgress(double f, string step)
    {
        if (_cts == null) return;
        Progress.Value = f;
        StepText.Text = $"{step}… {f:P0}";
        var el = _clock.Elapsed;
        EtaText.Text = f > 0.03 ? $"{FormatSpan(el)} elapsed, ~{FormatSpan(TimeSpan.FromSeconds(el.TotalSeconds * (1 - f) / f))} left" : FormatSpan(el);
    }

    private void AppendLog(string line)
    {
        if (LogBox.LineCount > 2000) LogBox.Clear();
        LogBox.AppendText(line + "\n");
        if (LogExpander.IsExpanded) LogBox.ScrollToEnd();
    }

    private static string LastLines(string s, int n) => string.Join("\n", s.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(n));
    private static string FormatSpan(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        if (_cts != null)
        {
            _cts.Cancel();
            return;
        }
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_cts != null)
        {
            if (MessageBox.Show(this, "Cancel the export?", "Export", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _cts.Cancel();
        }
        base.OnClosing(e);
    }

    private void OnPlay(object sender, RoutedEventArgs e)
    {
        if (_outputPath != null) Process.Start(new ProcessStartInfo(_outputPath) { UseShellExecute = true });
    }

    private void OnShowFolder(object sender, RoutedEventArgs e)
    {
        if (_outputPath != null) Process.Start("explorer.exe", $"/select,\"{_outputPath}\"");
    }
}
