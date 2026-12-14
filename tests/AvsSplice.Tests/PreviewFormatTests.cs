// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App.Dialogs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// "Preview in YV24" is a project preference: the preview graph is built in 4:4:4 (no chroma
/// placement to resolve, so AviSynth does not decode a frame per overlay while merely evaluating)
/// while saved and exported scripts keep the project colour format.
/// </summary>
public class PreviewFormatTests
{
    [Fact]
    public void PreviewInYv24_DefaultsToOn_AndSurvivesSavingAndLoadingOldProjects()
    {
        Assert.True(new ProjectSettings().PreviewInYv24);

        string json = ProjectFile.Serialize(new Project(), null);
        Assert.Contains("\"previewInYv24\": true", json);
        Assert.True(ProjectFile.Deserialize(json, null).Settings.PreviewInYv24);

        // Files saved before the option existed must not read back as off.
        string older = Regex.Replace(json, "\"previewInYv24\": true,\\s*", "");
        Assert.DoesNotContain("previewInYv24", older);
        Assert.True(ProjectFile.Deserialize(older, null).Settings.PreviewInYv24);
    }

    [Fact]
    public void PreviewInYv24_OffKeepsTheSubsampledGraph()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "m1", Path = @"D:\v\clip.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = new Rational(30, 1), PixelFormat = "yuv420p", DurationSeconds = 10 },
        });
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "m1", In = 0, Out = 29 });
        Edits.AddBlankClip(p, 10);

        string on = ScriptGenerator.Generate(p, new GeneratorOptions { Render444 = p.Settings.PreviewInYv24 }).Text;
        p.Settings.PreviewInYv24 = false;
        string off = ScriptGenerator.Generate(p, new GeneratorOptions { Render444 = p.Settings.PreviewInYv24 }).Text;

        Assert.Contains("ConvertToYV24", on);
        Assert.DoesNotContain("ConvertToYV24", off);
        Assert.Equal(ScriptGenerator.Generate(p).Text, off);
    }

    [Theory]
    [InlineData(PixelType.YV12, true)]
    [InlineData(PixelType.YV16, true)]
    [InlineData(PixelType.YV24, false)]
    [InlineData(PixelType.RGB32, false)]
    public void ProjectDialogOnlyOffersTheOptionForSubsampledFormats(PixelType pixelType, bool enabled) => OnSta(() =>
    {
        var dialog = new ProjectSettingsDialog(new() { PixelType = pixelType }, isNew: false);
        var box = (CheckBox)dialog.FindName("PreviewYv24Box");
        Assert.True(box.IsChecked);
        Assert.Equal(enabled, box.IsEnabled);

        var combo = (ComboBox)dialog.FindName("PixelTypeBox");
        // Sits under the colour format row and never hides, so the dialog does not reflow.
        Assert.Equal(Grid.GetRow(combo) + 1, Grid.GetRow(box));
        Assert.Equal(Grid.GetRow(combo) + 2, Grid.GetRow((ComboBox)dialog.FindName("FitBox")));
        combo.SelectedIndex = 0; // YV12
        Assert.True(box.IsEnabled);
        combo.SelectedIndex = 3; // RGB32
        Assert.False(box.IsEnabled);
        Assert.Equal(Visibility.Visible, box.Visibility);

        var grid = (Grid)dialog.FindName("FormatGrid");
        var label = Assert.IsType<Label>(grid.Children.Cast<UIElement>()
            .Single(e => Grid.GetRow(e) == Grid.GetRow(box) && Grid.GetColumn(e) == 0));
        Assert.Equal("Preview in YV24", label.Content);
        Assert.Equal("(greatly improves preview update speed)", Assert.IsType<TextBlock>(box.Content).Text);
    });

    [Theory]
    [InlineData(true, PixelType.YV12, false, false)]
    [InlineData(false, PixelType.YV12, false, false)]
    [InlineData(true, PixelType.RGB32, false, true)]
    [InlineData(false, PixelType.RGB32, false, false)]
    public void ProjectDialogSavesTheChoiceOnlyWhereItApplies(bool initial, PixelType pixelType, bool check, bool expected) => OnSta(() =>
    {
        var dialog = new ProjectSettingsDialog(new() { PreviewInYv24 = initial, PixelType = pixelType }, isNew: false);
        ((CheckBox)dialog.FindName("PreviewYv24Box")).IsChecked = check;

        Accept(dialog);
        Assert.Equal(expected, dialog.Result.PreviewInYv24);
    });

    [Fact]
    public void ProjectDialogHidesTheOptionInSimpleModeAndPreservesIt() => OnSta(() =>
    {
        var dialog = new ProjectSettingsDialog(new() { PreviewInYv24 = false }, isNew: false, simpleMode: true);
        Assert.Equal(Visibility.Collapsed, ((CheckBox)dialog.FindName("PreviewYv24Box")).Visibility);

        Accept(dialog);
        Assert.False(dialog.Result.PreviewInYv24);
    });

    private static void Accept(ProjectSettingsDialog dialog)
    {
        // DialogResult requires a shown modal window.
        dialog.Loaded += (_, _) => typeof(ProjectSettingsDialog)
            .GetMethod("OnOk", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(dialog, [dialog, new RoutedEventArgs()]);
        Assert.True(dialog.ShowDialog());
    }

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA test timed out");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
