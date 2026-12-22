// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AvsSplice.App.Dialogs;

public partial class OptionsDialog : Window
{
    private readonly AppSettings _settings;
    private readonly List<(TextBox Box, Action<string> Set)> _rows = [];

    internal OptionsDialog(AppSettings settings, bool effectiveAutomation)
    {
        InitializeComponent();
        _settings = settings;
        AddRow("ffprobe.exe", settings.FfprobePath, v => settings.FfprobePath = v, "ffprobe.exe|ffprobe.exe", () => Detect(s => s.FfprobePath = "", () => Tools.Ffprobe));
        AddRow("ffmpeg.exe", settings.FfmpegPath, v => settings.FfmpegPath = v, "ffmpeg (*.exe)|*.exe", () => Detect(s => s.FfmpegPath = "", () => Tools.Ffmpeg));
        AddRow("qaac.exe", settings.QaacPath, v => settings.QaacPath = v, "qaac (*.exe)|*.exe", () => Detect(s => s.QaacPath = "", () => Tools.Qaac));
        AddRow("ffms2.dll", settings.Ffms2Path, v => settings.Ffms2Path = v, "ffms2.dll|ffms2.dll", () => Detect(s => s.Ffms2Path = "", () => Tools.Ffms2) ?? "(plugin autoload)");
        AddRow("LSMASHSource.dll", settings.LsmashPath, v => settings.LsmashPath = v, "LSMASHSource.dll|LSMASHSource.dll", () => Detect(s => s.LsmashPath = "", () => Tools.Lsmash) ?? "(plugin autoload)");
        AddRow("ImageSeq.dll", settings.ImageSeqPath, v => settings.ImageSeqPath = v, "ImageSeq.dll|ImageSeq.dll", () => Detect(s => s.ImageSeqPath = "", () => Tools.ImageSeq) ?? "(plugin autoload)");
        AutosaveSecondsBox.Text = settings.AutosaveSeconds.ToString(CultureInfo.InvariantCulture);
        AutomationEnabledBox.IsChecked = effectiveAutomation || settings.AutomationEnabled;
        UpdateSaveMcpButton();
    }

    private void OnAutomationEnabledChanged(object sender, RoutedEventArgs e) => UpdateSaveMcpButton();

    private void UpdateSaveMcpButton() =>
        SaveMcpConfigButton.IsEnabled = AutomationEnabledBox.IsChecked == true;

    internal static string BuildMcpConfigJson(string mcpExePath)
    {
        var config = new Dictionary<string, object>
        {
            ["mcpServers"] = new Dictionary<string, object>
            {
                ["avssplice"] = new Dictionary<string, string> { ["command"] = mcpExePath },
            },
        };
        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
    }

    private void OnSaveMcpConfig(object sender, RoutedEventArgs e)
    {
        string mcpExe = Path.Combine(AppContext.BaseDirectory, "AvsSplice.Mcp.exe");
        if (!File.Exists(mcpExe))
        {
            MessageBox.Show(this, $"Bundled MCP bridge not found:\n{mcpExe}", "Save mcp.json",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save MCP configuration",
            Filter = "MCP configuration (*.json)|*.json|All files|*.*",
            DefaultExt = ".json",
            FileName = "mcp.json",
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, BuildMcpConfigJson(mcpExe));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save {Path.GetFileName(dlg.FileName)}:\n{ex.Message}", "Save mcp.json",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>What auto-detection would find if the setting were cleared.</summary>
    private string? Detect(Action<AppSettings> clear, Func<string?> probe)
    {
        var saved = Tools.Settings;
        var tmp = new AppSettings();
        clear(tmp);
        Tools.Settings = tmp;
        try { return probe(); }
        finally { Tools.Settings = saved; }
    }

    private void AddRow(string label, string value, Action<string> set, string filter, Func<string?> detected)
    {
        int row = PathGrid.RowDefinitions.Count;
        PathGrid.RowDefinitions.Add(new RowDefinition());
        var lbl = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var box = new TextBox { Text = value, Margin = new Thickness(0, 3, 0, 3), VerticalContentAlignment = VerticalAlignment.Center };
        string hint = detected() ?? "(not found)";
        // Grey hint when empty.
        var hintBrush = new VisualBrush(new TextBlock { Text = hint, Foreground = Brushes.Gray, Margin = new Thickness(3, 0, 0, 0) })
        {
            AlignmentX = AlignmentX.Left, Stretch = Stretch.None,
        };
        void UpdateHint() => box.Background = box.Text.Length == 0 ? hintBrush : Brushes.White;
        box.TextChanged += (_, _) => UpdateHint();
        UpdateHint();

        var browse = new Button { Content = "…", Width = 30, Margin = new Thickness(6, 3, 0, 3) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter + "|All files|*.*" };
            if (File.Exists(box.Text)) dlg.InitialDirectory = Path.GetDirectoryName(box.Text);
            if (dlg.ShowDialog(this) == true) box.Text = dlg.FileName;
        };
        Grid.SetRow(lbl, row);
        Grid.SetRow(box, row);
        Grid.SetColumn(box, 1);
        Grid.SetRow(browse, row);
        Grid.SetColumn(browse, 2);
        PathGrid.Children.Add(lbl);
        PathGrid.Children.Add(box);
        PathGrid.Children.Add(browse);
        _rows.Add((box, set));
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(AutosaveSecondsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int autosave)
            || autosave is < 0 or > 3600)
        {
            MessageBox.Show(this, "Autosave must be a whole number of seconds between 0 (off) and 3600.",
                "Options", MessageBoxButton.OK, MessageBoxImage.Warning);
            AutosaveSecondsBox.Focus();
            return;
        }
        foreach (var (box, set) in _rows)
        {
            string v = box.Text.Trim().Trim('"');
            if (v.Length > 0 && !File.Exists(v))
            {
                MessageBox.Show(this, $"File not found:\n{v}", "Options", MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
        }
        foreach (var (box, set) in _rows) set(box.Text.Trim().Trim('"'));
        Tools.Refresh(); // re-resolve with the new paths (and pick up tools installed since startup)
        _settings.AutosaveSeconds = autosave;
        _settings.AutomationEnabled = AutomationEnabledBox.IsChecked == true;
        _settings.Save();
        DialogResult = true;
    }
}
