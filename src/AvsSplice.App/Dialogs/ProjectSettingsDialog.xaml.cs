// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Dialogs;

public partial class ProjectSettingsDialog : Window
{
    private readonly bool _simpleMode;
    public ProjectSettings Result { get; private set; }
    public bool MatchFirstClipChecked => MatchFirstClip.IsChecked == true;

    /// <param name="isNew">Shows the "match first clip" option.</param>
    /// <param name="ffms2Available">Overrides plugin discovery (tests); null uses the real lookup.</param>
    /// <param name="lsmashAvailable">Overrides plugin discovery (tests); null uses the real lookup.</param>
    public ProjectSettingsDialog(ProjectSettings initial, bool isNew, bool simpleMode = false,
        bool? ffms2Available = null, bool? lsmashAvailable = null)
    {
        InitializeComponent();
        _simpleMode = simpleMode;
        if (simpleMode)
        {
            foreach (UIElement field in FormatGrid.Children)
                if (Grid.GetRow(field) is 2 or 3 or 4 or 5 or 7 or 8) field.Visibility = Visibility.Collapsed;
        }
        Title = isNew ? "New project" : "Project settings";
        Result = initial.Clone();
        MatchFirstClip.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;

        WidthBox.Text = initial.Width.ToString(CultureInfo.InvariantCulture);
        HeightBox.Text = initial.Height.ToString(CultureInfo.InvariantCulture);
        FpsBox.Text = FormatFps(initial.Fps);
        Select(PixelTypeBox, initial.PixelType.ToString());
        PreviewYv24Box.IsChecked = initial.PreviewInYv24;
        UpdatePreviewOption();
        Select(AudioRateBox, initial.AudioRate.ToString(CultureInfo.InvariantCulture));
        Select(ChannelsBox, initial.AudioChannels.ToString(CultureInfo.InvariantCulture));
        Select(FitBox, initial.Fit.ToString());
        ConfigureSourceLoader(initial.SourceLoader, ffms2Available ?? Tools.Ffms2 != null, lsmashAvailable ?? Tools.Lsmash != null);
        // Preserve resizers from hand-edited projects, including plugin-provided filters.
        if (!ResizerBox.Items.Cast<ComboBoxItem>().Any(item => (string?)item.Tag == initial.Resizer))
            ResizerBox.Items.Add(new ComboBoxItem { Content = initial.Resizer, Tag = initial.Resizer });
        Select(ResizerBox, initial.Resizer);
        ImageSecondsBox.Text = initial.Fps.SecondsFor(initial.DefaultImageFrames).ToString("0.##", CultureInfo.InvariantCulture);
    }

    public static string FormatFps(Rational fps) => fps.Den switch
    {
        1 => fps.Num.ToString(CultureInfo.InvariantCulture),
        1001 => fps.Value.ToString("0.###", CultureInfo.InvariantCulture),
        _ => $"{fps.Num}/{fps.Den}",
    };

    private static void Select(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
            if ((string?)item.Tag == tag) { box.SelectedItem = item; return; }
        box.SelectedIndex = 0;
    }

    private static string TagOf(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

    /// <summary>
    /// The option only means something for subsampled projects: YV24 and RGB32 are already
    /// previewed without a chroma-placement lookup. It stays visible but read-only there so the
    /// dialog does not reflow when the colour format changes.
    /// </summary>
    private void UpdatePreviewOption()
    {
        PixelType pt = Enum.Parse<PixelType>(TagOf(PixelTypeBox));
        PreviewYv24Box.IsEnabled = pt is PixelType.YV12 or PixelType.YV16;
    }

    private void OnPixelTypeChanged(object sender, SelectionChangedEventArgs e) => UpdatePreviewOption();

    /// <summary>
    /// A loader that cannot be found must not stay selectable. With one plugin present the
    /// choice is fixed to it (a saved project keeps its loader until settings are opened);
    /// with both present the saved choice is kept and both remain selectable.
    /// </summary>
    private void ConfigureSourceLoader(SourceLoader initial, bool ffms2Available, bool lsmashAvailable)
    {
        if (ffms2Available && lsmashAvailable)
        {
            Select(SourceLoaderBox, initial.ToString());
            return;
        }

        SourceLoaderBox.IsEnabled = false;
        if (ffms2Available)
        {
            Select(SourceLoaderBox, SourceLoader.FFMS2.ToString());
            SourceLoaderBox.ToolTip = "FFMS2 is the only source plugin found on this machine, so the loader is fixed to it.";
        }
        else if (lsmashAvailable)
        {
            Select(SourceLoaderBox, SourceLoader.LSMASHWorks.ToString());
            SourceLoaderBox.ToolTip = "L-SMASH is the only source plugin found on this machine, so the loader is fixed to it.";
        }
        else
        {
            Select(SourceLoaderBox, initial.ToString());
            SourceLoaderBox.ToolTip = "No FFMS2 or L-SMASH source plugin was found. Install one or set its path in File → Options.";
        }
    }

    private void OnMatchChanged(object sender, RoutedEventArgs e)
    {
        bool match = MatchFirstClip.IsChecked == true;
        // Only size, fps and audio come from the first clip. Processing choices and
        // the default content duration still belong to the user.
        foreach (UIElement field in FormatGrid.Children)
        {
            if (Grid.GetRow(field) is not (0 or 1 or 2)) continue;
            field.IsEnabled = !match;
            field.Opacity = match ? 0.6 : 1;
        }
    }

    private void OnSizePreset(object sender, SelectionChangedEventArgs e)
    {
        if (SizePresets.SelectedItem is ComboBoxItem { Tag: string t })
        {
            var parts = t.Split('x');
            WidthBox.Text = parts[0];
            HeightBox.Text = parts[1];
            SizePresets.SelectedIndex = 0;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var s = Result.Clone();
        var pt = _simpleMode ? s.PixelType : Enum.Parse<PixelType>(TagOf(PixelTypeBox));
        int mod = pt == PixelType.RGB32 ? 1 : 2;

        if (!int.TryParse(WidthBox.Text, out int w) || !int.TryParse(HeightBox.Text, out int h) || w < 16 || h < 16 || w > 16384 || h > 16384)
        {
            ErrorText.Text = "Enter a frame size between 16 and 16384.";
            return;
        }
        if (w % mod != 0 || h % mod != 0)
        {
            ErrorText.Text = $"{pt} needs an even width and height.";
            return;
        }
        if (!Rational.TryParse(FpsBox.Text.Trim(), out var fps) || !fps.IsValid || fps.Value > 300)
        {
            ErrorText.Text = "Enter a frame rate such as 30, 29.97 or 30000/1001.";
            return;
        }
        double imgSec = s.Fps.SecondsFor(s.DefaultImageFrames);
        if (!_simpleMode && (!double.TryParse(ImageSecondsBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out imgSec) || !double.IsFinite(imgSec) || imgSec <= 0))
        {
            ErrorText.Text = "Enter a default content length in seconds.";
            return;
        }

        s.Width = w;
        s.Height = h;
        s.Fps = fps;
        s.PixelType = pt;
        if (!_simpleMode)
        {
            s.AudioRate = int.Parse(TagOf(AudioRateBox), CultureInfo.InvariantCulture);
            s.AudioChannels = int.Parse(TagOf(ChannelsBox), CultureInfo.InvariantCulture);
            s.Resizer = TagOf(ResizerBox);
            s.SourceLoader = Enum.Parse<SourceLoader>(TagOf(SourceLoaderBox));
            // Read-only where it cannot apply, so the stored choice is never overwritten by it.
            if (PreviewYv24Box.IsEnabled) s.PreviewInYv24 = PreviewYv24Box.IsChecked == true;
        }
        s.Fit = Enum.Parse<FitMode>(TagOf(FitBox));
        // Use the original duration, not the rounded hidden textbox; a no-op must preserve
        // all hidden settings, even nonstandard rates/channels/resizers from existing files.
        if (!_simpleMode || fps != Result.Fps)
            s.DefaultImageFrames = Math.Max(1, fps.FramesFor(imgSec));
        Result = s;
        DialogResult = true;
    }
}
