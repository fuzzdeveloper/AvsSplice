// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Windows.Input;
using AvsSplice.App.Dialogs;
using AvsSplice.Core.Generation;

namespace AvsSplice.App;

public partial class MainWindow
{
    /// <summary>
    /// The open export window. Export is non-modal so the project can be edited while it encodes,
    /// but only one export window (and so one export) can exist at a time: the command is disabled
    /// while it is open.
    /// </summary>
    private ExportDialog? _exportDialog;

    private void OnExport(object sender, ExecutedRoutedEventArgs e) => ShowExport();

    private void CanExport(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _exportDialog == null;

    private void ShowExport()
    {
        if (_exportDialog is { } open)
        {
            open.Activate();
            return;
        }

        Preview.Stop();
        var fps = _project.Settings.Fps;
        // Snapshot: the dialog exports the timeline as it was when Export was invoked, so edits
        // made while it encodes (or while it is only open) do not change its script or frame range.
        var g = ScriptGenerator.Generate(_project, GeneratorOptions());
        // An unsaved project has no name, so suggest the first clip's file name (empty clips and
        // empty groups skipped) rather than a generic "video".
        string baseName = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath)
            : _project.FirstMedia() is { } first ? Path.GetFileNameWithoutExtension(first.Path) + "-exported"
            : "video";
        string baseDir = _projectPath != null ? Path.GetDirectoryName(_projectPath)!
            : _project.Media.FirstOrDefault() is { } m ? Path.GetDirectoryName(m.Path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        var timeline = new ExportSource(
            () =>
            {
                if (g.FrameCount == 0) return (null, "The timeline is empty.");
                if (g.Errors.Count > 0) return (null, "Fix these first:\n" + string.Join("\n", g.Errors.Select(e => e.Describe())));
                string path = Path.Combine(baseDir, $".avssplice-export-{Environment.ProcessId}-{Guid.NewGuid():N}.avs");
                File.WriteAllText(path, g.Text);
                return (path, null);
            },
            fps.SecondsFor(g.FrameCount),
            Path.Combine(baseDir, baseName + ".mp4"), g.FrameCount);

        var dlg = new ExportDialog(_settings, timeline, _tempDir) { Owner = this };
        _exportDialog = dlg;
        dlg.Closed += (_, _) =>
        {
            _exportDialog = null;
            CommandManager.InvalidateRequerySuggested(); // re-enable Export in the menu/button/hotkey
        };
        CommandManager.InvalidateRequerySuggested();
        dlg.Show();
    }
}
