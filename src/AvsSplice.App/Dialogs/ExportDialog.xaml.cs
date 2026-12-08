// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.Core.Export;

namespace AvsSplice.App.Dialogs;

/// <summary>The timeline to export (script generated on demand).</summary>
internal sealed record ExportSource(Func<(string? ScriptPath, string? Error)> PrepareScript, double DurationSeconds, string DefaultOutput, int FrameCount);

public partial class ExportDialog : Window
{
    private readonly AppSettings _settings;
    private readonly bool _simpleMode;
    private readonly ExportSource _timeline;
    private readonly string _tempDir;
    private CancellationTokenSource? _cts;
    private bool _closeWhenDone; // a running export was cancelled by closing: close after cleanup
    private bool _finished;       // a successful export ends this window: close it to export again
    private string? _outputPath;
    private readonly Stopwatch _clock = new();
    private readonly ExportSettings _draft;
    private bool _ready;
    private bool _loadingControls;

    internal ExportDialog(AppSettings settings, ExportSource timeline, string tempDir)
    {
        InitializeComponent();
        _settings = settings;
        _simpleMode = settings.SimpleMode == true;
        if (_simpleMode)
        {
            Width = 620;
            foreach (var element in new UIElement[] { TypeLabel, TypeBox, TuneLabel, TunePanel, AudioLabel, AudioPanel, VideoLabel, VideoPanel, VideoBox, ContainerLabel, ContainerPanel, RangeLabel, RangePanel, ExtraPanel })
                element.Visibility = Visibility.Collapsed;
        }
        _timeline = timeline;
        ResetRangeFields();
        _tempDir = tempDir;
        OutputBox.Text = timeline.DefaultOutput;

        _draft = settings.Export.Clone();
        if (_simpleMode)
        {
            _draft.Type = ExportType.Video;
            _draft.Video = VideoEncoder.X264;
            _draft.Container = VideoContainer.Mp4;
            _draft.Tune = "";
            _draft.Audio = AudioEncoder.FfmpegAac;
            _draft.ExtraArguments = "";
            _draft.Vp9TwoPass = false;
        }
        var s = _draft;
        foreach (var p in ExportSettings.Presets) PresetBox.Items.Add(p);
        foreach (var t in ExportSettings.Tunes) TuneBox.Items.Add(t.Length == 0 ? "(no tune)" : t);
        PresetBox.SelectedItem = s.Preset;
        TuneBox.SelectedItem = s.Tune.Length == 0 ? "(no tune)" : s.Tune;
        CrfSlider.Value = s.Crf;
        QaacBox.Text = s.QaacTvbr.ToString(CultureInfo.InvariantCulture);
        AacBox.Text = s.AacBitrateKbps.ToString(CultureInfo.InvariantCulture);
        FdkBox.Text = s.FdkVbr.ToString(CultureInfo.InvariantCulture);
        OpusBox.Text = s.OpusBitrateKbps.ToString(CultureInfo.InvariantCulture);
        VorbisBox.Text = s.VorbisQuality.ToString(CultureInfo.InvariantCulture);
        Mp3Box.Text = s.Mp3BitrateKbps.ToString(CultureInfo.InvariantCulture);
        TypeBox.SelectedIndex = s.Type == ExportType.AudioOnly ? 1 : 0;
        ExtraBox.Text = s.ExtraArguments;
        Vp9TwoPassBox.IsChecked = s.Vp9TwoPass;

        string? ffmpeg = Tools.Ffmpeg;
        bool haveQaac = !_simpleMode && Tools.Qaac != null;
        bool haveFdk = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, "libfdk_aac");
        AudioQaac.IsEnabled = haveQaac;
        AudioFdk.IsEnabled = haveFdk;
        AudioOpus.IsEnabled = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, "libopus");
        AudioVorbis.IsEnabled = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, "libvorbis");
        AudioFfmpeg.IsEnabled = _simpleMode || FfmpegEncoders.Supports(ffmpeg, "aac");
        AudioMp3.IsEnabled = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, "libmp3lame");
        AudioFlac.IsEnabled = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, "flac");
        foreach (int bits in new[] { 16, 24 })
            WavBitsBox.Items.Add(new ComboBoxItem { Content = bits.ToString(CultureInfo.InvariantCulture), Tag = bits,
                IsEnabled = !_simpleMode && FfmpegEncoders.Supports(ffmpeg, bits == 16 ? "pcm_s16le" : "pcm_s24le") });
        WavBitsBox.SelectedItem = WavBitsBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == s.WavBits && i.IsEnabled)
            ?? WavBitsBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
        AudioWav.IsEnabled = WavBitsBox.Items.Cast<ComboBoxItem>().Any(i => i.IsEnabled);
        if (!AudioWav.IsEnabled) AudioWav.ToolTip = "The selected ffmpeg build does not include 16- or 24-bit PCM encoding.";
        AudioWav.Checked += OnAudioChanged;
        foreach (var (button, name) in new[] { (AudioFdk, "libfdk_aac"), (AudioOpus, "libopus"), (AudioVorbis, "libvorbis"), (AudioFfmpeg, "aac"), (AudioMp3, "libmp3lame"), (AudioFlac, "flac") })
        {
            if (!button.IsEnabled) button.ToolTip = $"The selected ffmpeg build does not include {name}.";
            button.Checked += OnAudioChanged;
        }
        AudioQaac.Checked += OnAudioChanged;
        if (!haveQaac) AudioQaac.ToolTip = "qaac was not found. Set its path in File → Options.";

        // Keep an explicit saved choice if it is available; otherwise prefer qaac, then FDK, then native.
        RadioButton chosen = _simpleMode ? AudioFfmpeg : s.Audio switch
        {
            AudioEncoder.Qaac when haveQaac => AudioQaac,
            AudioEncoder.FdkAac when haveFdk => AudioFdk,
            AudioEncoder.FfmpegAac when AudioFfmpeg.IsEnabled => AudioFfmpeg,
            AudioEncoder.Opus when AudioOpus.IsEnabled => AudioOpus,
            AudioEncoder.Vorbis when AudioVorbis.IsEnabled => AudioVorbis,
            AudioEncoder.Mp3 when AudioMp3.IsEnabled => AudioMp3,
            AudioEncoder.Flac when AudioFlac.IsEnabled => AudioFlac,
            AudioEncoder.Wav when AudioWav.IsEnabled => AudioWav,
            _ => haveQaac ? AudioQaac : haveFdk ? AudioFdk : AudioFfmpeg,
        };
        chosen.IsChecked = true;
        foreach (var encoder in Enum.GetValues<VideoEncoder>())
        {
            bool available = _simpleMode ? encoder == VideoEncoder.X264 : FfmpegEncoders.Supports(ffmpeg, VideoEncoding.Name(encoder));
            VideoBox.Items.Add(new ComboBoxItem
            {
                Content = encoder switch
                {
                    VideoEncoder.X264 => "libx264 (H.264)", VideoEncoder.X265 => "libx265 (H.265 / HEVC)",
                    VideoEncoder.Vp9 => "libvpx-vp9 (VP9)", VideoEncoder.SvtAv1 => "libsvtav1 (AV1)", _ => "libaom-av1 (AV1)",
                },
                Tag = encoder, IsEnabled = available,
                ToolTip = available ? null : $"The selected ffmpeg build does not include {VideoEncoding.Name(encoder)}.",
            });
        }
        VideoBox.SelectedItem = VideoBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (VideoEncoder)i.Tag == s.Video && i.IsEnabled)
            ?? VideoBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
        if (s.Type == ExportType.Video && VideoBox.SelectedItem is ComboBoxItem item) _draft.Video = (VideoEncoder)item.Tag;
        ContainerBox.SelectedIndex = s.Container == VideoContainer.Mkv ? 1 : 0;
        _ready = true;
        LoadVideoControls();
        UpdateTypeControls();
        UpdateContainer();
        UpdateAudioControls();
        UpdateRangeControls();
    }

    private void ResetRangeFields()
    {
        StartFrameBox.Text = "0";
        EndFrameBox.Text = (_timeline.FrameCount - 1).ToString(CultureInfo.InvariantCulture);
    }

    private void OnRangeChanged(object sender, RoutedEventArgs e)
    {
        if (_ready) UpdateRangeControls();
    }

    private void OnRangeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_ready) UpdateRangeHint();
    }

    private void UpdateRangeControls()
    {
        bool entire = _simpleMode || EntireVideoBox.IsChecked == true;
        StartFrameBox.IsEnabled = EndFrameBox.IsEnabled = !entire;
        if (entire) ResetRangeFields();
        UpdateRangeHint();
    }

    private ExportRange? ReadRange() => _simpleMode || EntireVideoBox.IsChecked == true ? null
        : ExportRange.Parse(StartFrameBox.Text, EndFrameBox.Text, _timeline.FrameCount);

    private void UpdateRangeHint()
    {
        try
        {
            var range = ReadRange();
            RangeHint.Text = DescribeRange(range?.FrameCount ?? _timeline.FrameCount,
                range?.DurationSeconds(_timeline.FrameCount, _timeline.DurationSeconds) ?? _timeline.DurationSeconds);
        }
        catch (InvalidOperationException ex) { RangeHint.Text = "Invalid range"; RangeHint.ToolTip = ex.Message; return; }
        RangeHint.ToolTip = "End frame is inclusive. Range applies after the final video/audio composition.";
    }

    private static string DescribeRange(int frames, double seconds)
    {
        var duration = TimeSpan.FromSeconds(seconds);
        string format = duration.TotalHours >= 24 ? @"d\.hh\:mm\:ss\.fff" : @"hh\:mm\:ss\.fff";
        return $"{frames:N0} {(frames == 1 ? "frame" : "frames")} · {duration.ToString(format, CultureInfo.InvariantCulture)}";
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _draft.Type = TypeBox.SelectedIndex == 1 ? ExportType.AudioOnly : ExportType.Video;
        if (_draft.Type == ExportType.Video && VideoBox.SelectedItem is ComboBoxItem item) _draft.Video = (VideoEncoder)item.Tag;
        LoadVideoControls();
        UpdateTypeControls();
        UpdateContainer();
    }

    private void UpdateTypeControls()
    {
        bool video = _draft.Type == ExportType.Video;
        Title = video ? "Export video" : "Export audio";
        foreach (var control in new UIElement[] { VideoLabel, VideoPanel, ContainerLabel, ContainerPanel })
            control.Visibility = video && !_simpleMode ? Visibility.Visible : Visibility.Collapsed;
        foreach (var control in new UIElement[] { QualityLabel, QualityPanel, PresetLabel, PresetPanel })
            control.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetHint == null) return;
        if (_ready && !_loadingControls && PresetBox.SelectedItem is string speed)
            VideoEncoding.SetControls(_draft, (int)CrfSlider.Value, speed);
        UpdatePresetHint();
    }

    private void UpdatePresetHint()
    {
        if (_draft != null && _draft.Video is not (VideoEncoder.X264 or VideoEncoder.X265))
        {
            PresetHint.Text = "lower = slower encoding / better compression; higher = faster";
            return;
        }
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

    private void OnCrfChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_ready && !_loadingControls && PresetBox.SelectedItem is string speed)
            VideoEncoding.SetControls(_draft, (int)CrfSlider.Value, speed);
        UpdateCrfHint();
    }

    private void OnVideoChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || VideoBox.SelectedItem is not ComboBoxItem item) return;
        _draft.Video = (VideoEncoder)item.Tag;
        LoadVideoControls();
        UpdateContainer();
    }

    private void LoadVideoControls()
    {
        _loadingControls = true;
        try
        {
            PresetBox.Items.Clear();
            foreach (string speed in VideoEncoding.Speeds(_draft.Video)) PresetBox.Items.Add(speed);
            PresetBox.SelectedItem = VideoEncoding.Speed(_draft);
            if (PresetBox.SelectedItem == null) PresetBox.SelectedIndex = 0;
            CrfSlider.Minimum = _simpleMode ? 14 : 0;
            CrfSlider.Maximum = _simpleMode ? 35 : VideoEncoding.MaxCrf(_draft.Video);
            CrfSlider.Value = Math.Clamp(VideoEncoding.Quality(_draft), (int)CrfSlider.Minimum, (int)CrfSlider.Maximum);
            Vp9TwoPassBox.Visibility = !_simpleMode && _draft.Type == ExportType.Video && _draft.Video == VideoEncoder.Vp9 ? Visibility.Visible : Visibility.Collapsed;
            bool tune = !_simpleMode && _draft.Type == ExportType.Video && _draft.Video == VideoEncoder.X264;
            TuneLabel.Visibility = TunePanel.Visibility = tune ? Visibility.Visible : Visibility.Collapsed;
            PresetLabel.Text = _draft.Video switch
            {
                VideoEncoder.X264 => "x264 preset", VideoEncoder.X265 => "x265 preset",
                VideoEncoder.SvtAv1 => "SVT-AV1 preset", VideoEncoder.Vp9 => "Speed", _ => "Speed (cpu-used)",
            };
            UpdateCrfHint();
            UpdatePresetHint();
        }
        finally { _loadingControls = false; }
    }

    private AudioEncoder SelectedAudio => AudioWav.IsChecked == true ? AudioEncoder.Wav
        : AudioFlac.IsChecked == true ? AudioEncoder.Flac : AudioMp3.IsChecked == true ? AudioEncoder.Mp3
        : AudioOpus.IsChecked == true ? AudioEncoder.Opus
        : AudioVorbis.IsChecked == true ? AudioEncoder.Vorbis : AudioFdk.IsChecked == true ? AudioEncoder.FdkAac
        : AudioQaac.IsChecked == true ? AudioEncoder.Qaac : AudioEncoder.FfmpegAac;

    private void OnAudioChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        UpdateAudioControls();
        UpdateContainer();
    }

    private void UpdateAudioControls()
    {
        foreach (var (button, box) in new[] { (AudioFfmpeg, AacBox), (AudioFdk, FdkBox), (AudioQaac, QaacBox), (AudioOpus, OpusBox), (AudioVorbis, VorbisBox), (AudioMp3, Mp3Box) })
            box.IsEnabled = button.IsChecked == true && button.IsEnabled;
        WavBitsBox.IsEnabled = AudioWav.IsChecked == true && AudioWav.IsEnabled;
    }
    private void OnContainerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loadingControls) return;
        _draft.Container = ContainerBox.SelectedIndex == 1 ? VideoContainer.Mkv : VideoContainer.Mp4;
        UpdateOutputExtension();
    }

    private void UpdateContainer()
    {
        bool forced = _draft.Type == ExportType.Video && VideoEncoding.RequiresMkv(_draft.Video, SelectedAudio);
        _loadingControls = true;
        ContainerBox.IsEnabled = !forced;
        ContainerBox.SelectedIndex = forced || _draft.Container == VideoContainer.Mkv ? 1 : 0;
        ContainerHint.Text = forced ? "VP9 / Vorbis / FLAC / PCM exports use MKV for compatibility." : "";
        _loadingControls = false;
        UpdateOutputExtension();
    }

    private void UpdateOutputExtension()
    {
        var s = _draft.Clone();
        s.Audio = SelectedAudio;
        if (!string.IsNullOrWhiteSpace(OutputBox.Text)) OutputBox.Text = Path.ChangeExtension(OutputBox.Text.Trim().Trim('"'), ExportPlan.Extension(s));
    }

    private void UpdateCrfHint()
    {
        if (CrfValue == null) return;
        int crf = (int)CrfSlider.Value;
        CrfValue.Text = crf.ToString(CultureInfo.InvariantCulture);
        var encoder = _draft?.Video ?? VideoEncoder.X264;
        CrfHint.Text = QualityHint(encoder, crf);
        CrfHint.TextWrapping = TextWrapping.Wrap;
        CrfHint.ToolTip = encoder == VideoEncoder.X264 ? null
            : "Approximate quality guide based on x264 comparisons; results vary with source and preset. Lower CRF means higher quality.";
    }

    internal static string QualityHint(VideoEncoder encoder, int crf)
    {
        // Approximate bucket boundaries interpolated/extrapolated from the user's comparisons:
        // x264 19/23/27 ≈ x265 24/28/32, AOM/SVT 23/30/40, VP9 25/32/38.
        var (lossless, high, good, smaller) = encoder switch
        {
            VideoEncoder.X265 => (23, 27, 31, 35),
            VideoEncoder.AomAv1 or VideoEncoder.SvtAv1 => (21, 28, 37, 47),
            VideoEncoder.Vp9 => (23, 30, 36, 42),
            _ => (18, 22, 26, 30),
        };
        return crf <= lossless ? "visually lossless, large file"
            : crf <= high ? "high quality"
            : crf <= good ? "good quality"
            : crf <= smaller ? "smaller file, visible loss"
            : "small file, low quality";
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = $"{(_draft.Type == ExportType.AudioOnly ? "Audio" : "Video")} (*{ExportPlan.Extension(ReadContainerSettings())})|*{ExportPlan.Extension(ReadContainerSettings())}",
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

        ExportSettings s;
        ExportRange? range;
        double duration;
        try
        {
            s = ReadSettings();
            range = ReadRange();
            duration = range?.DurationSeconds(_timeline.FrameCount, _timeline.DurationSeconds) ?? _timeline.DurationSeconds;
        }
        catch (Exception ex) { ErrorText.Text = ex.Message; return; }
        if (s.Type == ExportType.Video && !FfmpegEncoders.Supports(ffmpeg, VideoEncoding.Name(s.Video)))
        { ErrorText.Text = $"This ffmpeg build does not include {VideoEncoding.Name(s.Video)}."; return; }
        string? audioName = AudioEncoding.Name(s);
        if (audioName != null && !FfmpegEncoders.Supports(ffmpeg, audioName))
        { ErrorText.Text = $"This ffmpeg build does not include {audioName}."; return; }
        if (s.OutputPath.Length == 0 || !Path.IsPathRooted(s.OutputPath)) { ErrorText.Text = "Choose where to save the export."; return; }
        s.OutputPath = Path.ChangeExtension(s.OutputPath, ExportPlan.Extension(s));
        OutputBox.Text = s.OutputPath;
        if (File.Exists(s.OutputPath) &&
            MessageBox.Show(this, $"{Path.GetFileName(s.OutputPath)} already exists. Replace it?", "Export",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var (script, error) = _timeline.PrepareScript();
        if (script == null) { ErrorText.Text = error ?? "Nothing to export."; return; }

        // Remember choices (not the output path).
        _settings.Export = RememberSettings(s);
        _settings.Save();

        IReadOnlyList<ExportStep> steps;
        string? rangeScript = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(s.OutputPath)!);
            string inputScript = script;
            if (range is { } selected)
            {
                // Keep Import's project-relative paths intact; never edit/retrim the source or qaac M4A.
                rangeScript = Path.Combine(Path.GetDirectoryName(script)!, $".avssplice-export-range-{Environment.ProcessId}-{Guid.NewGuid():N}.avs");
                File.WriteAllText(rangeScript, selected.Script(script));
                inputScript = rangeScript;
            }
            steps = ExportPlan.Build(s, inputScript, _tempDir, ffmpeg, Tools.Qaac);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            TryDelete(script);
            if (rangeScript != null) TryDelete(rangeScript);
            return;
        }

        SetRunning(true);
        _cts = new CancellationTokenSource();
        _clock.Restart();
        LogBox.Clear();
        AppendLog($"Range: frames {range?.StartFrame ?? 0}..{range?.EndFrame ?? (_timeline.FrameCount - 1)} (inclusive); {DescribeRange(range?.FrameCount ?? _timeline.FrameCount, duration)}");
        var runner = new ExportRunner();
        runner.Progress += (f, step) => Dispatcher.BeginInvoke(() => ShowProgress(f, step));
        runner.LogLine += line => Dispatcher.BeginInvoke(() => AppendLog(line));
        try
        {
            await runner.RunAsync(steps, duration, _cts.Token);
            _outputPath = s.OutputPath;
            _finished = true; // one export per window: settings freeze and Export disappears
            StepText.Text = $"Finished in {FormatSpan(_clock.Elapsed)} – {Path.GetFileName(s.OutputPath)} ({new FileInfo(s.OutputPath).Length / 1048576.0:0.0} MB)";
            EtaText.Text = "Close this window to export again.";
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
            if (rangeScript != null) TryDelete(rangeScript);
            foreach (var f in ExportPlan.TempFiles(_tempDir, steps)) TryDelete(f);
            _cts.Dispose();
            _cts = null;
            SetRunning(false);
            // Closing waits for this cleanup: another export reuses the same temp file names.
            if (_closeWhenDone) Close();
        }
    }

    private ExportSettings ReadContainerSettings()
    {
        var s = _draft.Clone();
        s.Audio = SelectedAudio;
        return s;
    }

    internal ExportSettings ReadSettings()
    {
        var s = ReadContainerSettings();
        if (s.Type == ExportType.Video)
        {
            if (VideoBox.SelectedItem is not ComboBoxItem { IsEnabled: true } || PresetBox.SelectedItem is not string speed)
                throw new InvalidOperationException("No supported video encoder is available.");
            VideoEncoding.SetControls(s, (int)CrfSlider.Value, speed);
        }
        s.OutputPath = OutputBox.Text.Trim().Trim('"');
        s.Tune = _simpleMode || TuneBox.SelectedIndex <= 0 ? "" : (string)TuneBox.SelectedItem;
        s.ExtraArguments = _simpleMode ? "" : ExtraBox.Text.Trim();
        s.Vp9TwoPass = !_simpleMode && Vp9TwoPassBox.IsChecked == true;
        FfmpegArguments.Parse(s.ExtraArguments);
        if (_simpleMode) s.AacBitrateKbps = Math.Clamp(_settings.Export.AacBitrateKbps, 32, 512);
        else switch (s.Audio)
        {
            case AudioEncoder.FfmpegAac: s.AacBitrateKbps = ReadNumber(AacBox, 32, 512, "AAC bitrate (kbps)"); break;
            case AudioEncoder.FdkAac: s.FdkVbr = ReadNumber(FdkBox, 1, 5, "FDK AAC VBR"); break;
            case AudioEncoder.Qaac: s.QaacTvbr = ReadNumber(QaacBox, 0, 127, "qaac quality"); break;
            case AudioEncoder.Opus: s.OpusBitrateKbps = ReadNumber(OpusBox, 6, 512, "Opus bitrate (kbps)"); break;
            case AudioEncoder.Vorbis: s.VorbisQuality = ReadNumber(VorbisBox, -1, 10, "Vorbis quality"); break;
            case AudioEncoder.Mp3: s.Mp3BitrateKbps = ReadNumber(Mp3Box, 32, 320, "MP3 bitrate (kbps)"); break;
            case AudioEncoder.Wav:
                if (WavBitsBox.SelectedItem is not ComboBoxItem { IsEnabled: true } bits)
                    throw new InvalidOperationException("No supported PCM bit depth is available.");
                s.WavBits = (int)bits.Tag; break;
        }
        AudioEncoding.Arguments(s);
        return s;
    }

    internal ExportSettings RememberSettings(ExportSettings s)
    {
        var keep = _simpleMode ? _settings.Export.Clone() : s.Clone();
        if (_simpleMode) { keep.Crf = s.Crf; keep.Preset = s.Preset; }
        keep.OutputPath = "";
        return keep;
    }

    private static int ReadNumber(TextBox box, int min, int max, string label)
    {
        if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new InvalidOperationException($"{label} must be {min}–{max}.");
        return value;
    }

    private void SetRunning(bool running)
    {
        // After a successful export only Close (and the Done actions) remain: the snapshot is used
        // up, so another export needs a new window.
        SettingsPanel.IsEnabled = !running && !_finished;
        ProgressPanel.Visibility = Visibility.Visible;
        ExportButton.IsEnabled = !running && !_finished;
        ExportButton.Visibility = _finished ? Visibility.Collapsed : Visibility.Visible;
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
        if (_cts is not { } cts)
        {
            base.OnClosing(e);
            return;
        }
        // Ask once; a second close while the cancelled run is winding down just waits for it.
        if (!cts.IsCancellationRequested)
        {
            if (MessageBox.Show(this, "Cancel the export?", "Export", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            // The question pumps the dispatcher, so the export can finish (and dispose/clear _cts)
            // while it is up. Re-check rather than touch a disposed token source.
            if (!ReferenceEquals(_cts, cts))
            {
                base.OnClosing(e);
                return;
            }
            cts.Cancel();
        }
        StepText.Text = "Cancelling…";
        // Keep the window open until the runner has killed its processes and deleted its temp
        // files; a second export would reuse the same names. The finally block then closes it.
        _closeWhenDone = true;
        e.Cancel = true;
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
