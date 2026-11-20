using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using AvsEditor.Core.Export;

namespace AvsEditor.App.Dialogs;

/// <summary>What the dialog can export: the timeline (script generated on demand) or an existing .avs.</summary>
public sealed record ExportSource(string Label, Func<(string? ScriptPath, string? Error)> PrepareScript, double DurationSeconds, string DefaultOutput);

public partial class ExportDialog : Window
{
    private readonly AppSettings _settings;
    private readonly ExportSource _timeline;
    private readonly ExportSource? _script;
    private readonly string _tempDir;
    private CancellationTokenSource? _cts;
    private string? _outputPath;
    private readonly Stopwatch _clock = new();

    internal ExportDialog(AppSettings settings, ExportSource timeline, ExportSource? script, bool preferScript, string tempDir)
    {
        InitializeComponent();
        _settings = settings;
        _timeline = timeline;
        _script = script;
        _tempDir = tempDir;

        SourceTimeline.Content = timeline.Label;
        if (script != null)
        {
            SourceScript.Content = script.Label;
            SourceScript.IsChecked = preferScript;
        }
        else
        {
            SourceGroup.Visibility = Visibility.Collapsed;
        }

        var s = settings.Export;
        foreach (var p in ExportSettings.Presets) PresetBox.Items.Add(p);
        foreach (var t in ExportSettings.Tunes) TuneBox.Items.Add(t.Length == 0 ? "(no tune)" : t);
        PresetBox.SelectedItem = s.Preset;
        TuneBox.SelectedItem = s.Tune.Length == 0 ? "(no tune)" : s.Tune;
        CrfSlider.Value = s.Crf;
        QaacBox.Text = s.QaacTvbr.ToString(CultureInfo.InvariantCulture);
        AacBox.Text = s.AacBitrateKbps.ToString(CultureInfo.InvariantCulture);
        bool haveQaac = Tools.Qaac != null;
        AudioQaac.IsEnabled = haveQaac;
        if (!haveQaac) AudioQaac.Content += " – not found (set it in Options)";
        (s.Audio == AudioEncoder.Qaac && haveQaac ? AudioQaac : AudioFfmpeg).IsChecked = true;
        OnSourceChanged(this, new RoutedEventArgs());
        UpdateCrfHint();
    }

    private ExportSource Current => SourceScript.IsChecked == true && _script != null ? _script : _timeline;

    private void OnSourceChanged(object sender, RoutedEventArgs e)
    {
        if (OutputBox == null) return; // during InitializeComponent
        OutputBox.Text = Current.DefaultOutput;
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
            <= 26 => "good quality (25 = your usual)",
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
            Tune = TuneBox.SelectedIndex <= 0 ? "" : (string)TuneBox.SelectedItem,
            Audio = AudioQaac.IsChecked == true ? AudioEncoder.Qaac : AudioEncoder.FfmpegAac,
        };
        if (!int.TryParse(QaacBox.Text, out int q) || q is < 0 or > 127) { ErrorText.Text = "qaac quality must be 0–127."; return; }
        if (!int.TryParse(AacBox.Text, out int kbps) || kbps is < 32 or > 512) { ErrorText.Text = "AAC bitrate must be 32–512 kbps."; return; }
        s.QaacTvbr = q;
        s.AacBitrateKbps = kbps;
        if (s.OutputPath.Length == 0 || !Path.IsPathRooted(s.OutputPath)) { ErrorText.Text = "Choose where to save the video."; return; }
        if (!s.OutputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) s.OutputPath += ".mp4";
        if (File.Exists(s.OutputPath) &&
            MessageBox.Show(this, $"{Path.GetFileName(s.OutputPath)} already exists. Replace it?", "Export",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var (script, error) = Current.PrepareScript();
        if (script == null) { ErrorText.Text = error ?? "Nothing to export."; return; }

        // Remember choices (not the output path).
        var keep = s.Clone();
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
            await runner.RunAsync(steps, Current.DurationSeconds, _cts.Token);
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
