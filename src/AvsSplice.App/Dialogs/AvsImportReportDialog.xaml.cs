// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text;
using System.Windows;
using AvsSplice.Core.Import;

namespace AvsSplice.App.Dialogs;

public partial class AvsImportReportDialog : Window
{
    public AvsImportReportDialog(string scriptPath, AvsImportResult result, int missingMedia)
    {
        InitializeComponent();
        string name = Path.GetFileName(scriptPath);
        int warns = result.WarningCount;
        HeaderText.Text = warns == 0 && missingMedia == 0
            ? $"Imported {name}"
            : $"Imported {name} with {warns} warning{(warns == 1 ? "" : "s")}" +
              (missingMedia > 0 ? $" ({missingMedia} missing media file{(missingMedia == 1 ? "" : "s")})" : "");

        var s = result.Project.Settings;
        SummaryText.Text = $"{result.Summary}  •  {s.Width}×{s.Height}, {ProjectSettingsDialog.FormatFps(s.Fps)} fps, {s.PixelType}, {s.AudioRate} Hz";

        var sb = new StringBuilder();
        if (result.Diagnostics.Count == 0)
        {
            sb.AppendLine("No warnings or skipped operations.");
        }
        else
        {
            foreach (var d in result.Diagnostics)
            {
                string tag = d.Severity == AvsImportSeverity.Warning ? "[Warning]" : "[Info]";
                sb.AppendLine($"{tag} {d}");
            }
        }
        if (missingMedia > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"{missingMedia} media file(s) were not found on disk and are highlighted red in the media bin. Right-click a red row and choose Locate file… to relink.");
        }
        ReportBox.Text = sb.ToString().TrimEnd();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText($"{HeaderText.Text}\r\n{SummaryText.Text}\r\n\r\n{ReportBox.Text}"); }
        catch { /* clipboard busy */ }
    }

    private void OnOk(object sender, RoutedEventArgs e) => Close();
}
