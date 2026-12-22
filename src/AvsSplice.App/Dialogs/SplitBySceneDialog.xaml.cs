// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using AvsSplice.Core.Media;

namespace AvsSplice.App.Dialogs;

/// <summary>
/// Modal scene-change scan for one selected timeline clip. The scan runs in ffmpeg; on success
/// the dialog closes with <see cref="Timestamps"/> set, while failure (or cancellation) leaves
/// it open for another sensitivity or a close.
/// </summary>
public partial class SplitBySceneDialog : Window
{
    private readonly string _ffmpegPath;
    private readonly string _inputPath;
    private readonly bool _isAviSynthScript;
    private readonly double _scanStartSeconds;
    private readonly double _durationSeconds;
    private CancellationTokenSource? _cts;
    private bool _closeAfterCancel;

    public SplitBySceneDialog(string ffmpegPath, string inputPath, bool isAviSynthScript,
        string fileName, double scanStartSeconds, double durationSeconds)
    {
        InitializeComponent();
        _ffmpegPath = ffmpegPath;
        _inputPath = inputPath;
        _isAviSynthScript = isAviSynthScript;
        _scanStartSeconds = scanStartSeconds;
        _durationSeconds = durationSeconds;
        IntroText.Text = $"Find scene changes and split clip at them for:\n{fileName}";
        UpdateThresholdText();
    }

    public IReadOnlyList<double>? Timestamps { get; private set; }

    public double Threshold => ThresholdSlider.Value;

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateThresholdText();

    private void UpdateThresholdText()
    {
        if (ThresholdText != null)
            ThresholdText.Text = ThresholdSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        ErrorText.Text = "";
        _closeAfterCancel = false;
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetRunning(true);
        var progress = new Progress<double>(f =>
        {
            if (!ReferenceEquals(_cts, cts)) return;
            Progress.Value = f;
        });
        try
        {
            var result = await SceneDetection.DetectAsync(
                _ffmpegPath, _inputPath, _isAviSynthScript, ThresholdSlider.Value,
                _scanStartSeconds, _durationSeconds, progress, cts.Token);
            if (!ReferenceEquals(_cts, cts)) return;
            if (result.Error != null)
            {
                ReleaseRun(cts);
                ErrorText.Text = result.Error;
                StepText.Text = "Scene detection failed.";
                SetRunning(false);
                return;
            }
            Timestamps = result.Timestamps;
            ReleaseRun(cts);
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            ReleaseRun(cts);
            if (_closeAfterCancel)
            {
                _closeAfterCancel = false;
                Close();
            }
            else
            {
                SetRunning(false);
            }
        }
        catch (Exception ex)
        {
            ReleaseRun(cts);
            if (_closeAfterCancel)
            {
                _closeAfterCancel = false;
                Close();
                return;
            }
            ErrorText.Text = ex.Message;
            StepText.Text = "Scene detection failed.";
            SetRunning(false);
        }
    }

    private void ReleaseRun(CancellationTokenSource cts)
    {
        _cts = null;
        cts.Dispose();
    }

    private void SetRunning(bool running)
    {
        ControlsPanel.IsEnabled = !running;
        CancelButton.IsEnabled = true;
        StartButton.IsEnabled = !running;
        StartButton.Content = running ? "Scanning…" : "Start";
        ProgressPanel.Visibility = running || ErrorText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (running)
        {
            Progress.Value = 0;
            StepText.Text = "Scanning video for scene changes…";
            CancelButton.Content = "Cancel";
        }
        else
        {
            CancelButton.Content = "Close";
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_cts is { } cts)
        {
            _closeAfterCancel = true;
            if (!cts.IsCancellationRequested)
            {
                StepText.Text = "Cancelling…";
                CancelButton.IsEnabled = false;
                cts.Cancel();
            }
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }
}
