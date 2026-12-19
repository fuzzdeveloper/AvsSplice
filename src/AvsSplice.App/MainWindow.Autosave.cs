// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Windows;
using System.Windows.Threading;
using AvsSplice.Core;

namespace AvsSplice.App;

/// <summary>
/// Autosave and crash recovery. While the project has unsaved changes a timer writes it to
/// <c>%APPDATA%\AvsSplice\autosave</c> (see <see cref="Autosave"/>); the next start offers the
/// pending copy. The file is deleted when the project is saved, when another project replaces it
/// and when the window closes with its changes saved or deliberately discarded.
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _autosaveTimer = new();

    /// <summary>Where autosave files go. Read before every write, so tests can redirect it.</summary>
    private string _autosaveDir = Path.Combine(AppSettings.DataFolder, "autosave");

    /// <summary>The file this session writes (or the recovered one it adopted).</summary>
    private string? _autosaveFile;

    /// <summary>Project JSON of the last successful write, so unchanged edits are not rewritten.</summary>
    private string? _autosavedJson;

    /// <summary>One status line per failure streak, not one every interval.</summary>
    private bool _autosaveFailed;

    private void InitAutosave()
    {
        _autosaveTimer.Tick += (_, _) => AutosaveNow();
        ApplyAutosaveInterval();
    }

    /// <summary>(Re)starts the timer from the setting; 0 turns autosave off.</summary>
    private void ApplyAutosaveInterval()
    {
        _autosaveTimer.Stop();
        if (_settings.AutosaveSeconds <= 0) return;
        _autosaveTimer.Interval = TimeSpan.FromSeconds(_settings.AutosaveSeconds);
        _autosaveTimer.Start();
    }

    /// <summary>
    /// Writes the project if it is dirty and differs from the last write. Returns the file it
    /// went to, or null when there was nothing to write (or the write failed, which is logged).
    /// </summary>
    private string? AutosaveNow()
    {
        if (!_dirty) return null;
        try
        {
            string json = ProjectFile.Serialize(_project, null);
            // File.Exists as well: a sync tool or another instance may have removed the copy.
            if (json == _autosavedJson && _autosaveFile != null && File.Exists(_autosaveFile)) return null;
            // Keep writing the file a recovery adopted (its name may carry another process id).
            string target = _autosaveFile ?? Path.Combine(_autosaveDir, Autosave.FileNameFor(_projectPath));
            _autosaveFile = Autosave.WriteTo(target, json, _projectPath, DateTime.UtcNow);
            _autosavedJson = json;
            _autosaveFailed = false;
            return _autosaveFile;
        }
        catch (Exception ex)
        {
            App.Log($"Autosave to {_autosaveDir}: {ex}");
            if (!_autosaveFailed)
            {
                _autosaveFailed = true;
                SetStatus($"Could not autosave to {_autosaveDir}: {FirstLine(ex.Message)}");
            }
            return null;
        }
    }

    /// <summary>Forgets this session's autosave (it was saved, discarded, or recovered-and-saved).</summary>
    private void DiscardAutosave()
    {
        if (_autosaveFile != null) Autosave.Discard(_autosaveFile);
        if (_projectPath != null) Autosave.DiscardFor(_autosaveDir, _projectPath);
        _autosaveFile = null;
        _autosavedJson = null;
        _autosaveFailed = false;
    }

    // ---- Recovery at startup -------------------------------------------------------------

    /// <summary>
    /// Asks about a stale autosave once the window has actually painted. Opened straight from
    /// <c>Loaded</c> the message box would run before the first render and leave the main window
    /// blank white behind it (the dialog's nested message loop does not paint the owner).
    /// </summary>
    private void OnFirstContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstContentRendered;
        OfferRecovery();
    }

    /// <summary>Asks about an autosave left behind by a session that did not close normally.</summary>
    private void OfferRecovery()
    {
        Autosave.Prune(_autosaveDir);
        var pending = Autosave.LoadAll(_autosaveDir);
        if (pending.Count == 0) return;

        var offer = ChooseRecovery(pending, _projectPath);
        string name = offer.OriginalPath != null ? $"“{offer.Title}”" : "a project that was never saved";
        var answer = MessageBox.Show(this,
            $"AvsSplice did not close normally.\n\nRecover the unsaved changes to {name} from " +
            $"{offer.SavedUtc.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)}?",
            "Recover autosaved project", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            ApplyRecovery(offer);
            return;
        }

        Autosave.Discard(offer.FilePath);
        int others = pending.Count(p => p.FilePath != offer.FilePath);
        SetStatus(others == 0
            ? "Discarded the autosaved changes."
            : $"Discarded the autosaved changes; {others} other autosaved project(s) are kept in {_autosaveDir}.");
    }

    /// <summary>The autosave belonging to the project that is open, else the newest one.</summary>
    private static PendingAutosave ChooseRecovery(IReadOnlyList<PendingAutosave> pending, string? openPath)
    {
        if (openPath != null)
            foreach (var p in pending)
                if (p.OriginalPath != null && SamePath(p.OriginalPath, openPath)) return p;
        return pending[0];
    }

    /// <summary>Loads a recovered project as the open, unsaved project.</summary>
    private void ApplyRecovery(PendingAutosave pending)
    {
        SetProject(pending.Project, pending.OriginalPath);
        _dirty = true;
        TouchProject();
        AdoptAutosave(pending.FilePath);
        int missing = FlagMissingMedia();
        UpdateTitle();
        SetStatus($"Recovered “{pending.Title}” from {pending.SavedUtc.ToLocalTime():g}"
                  + (missing > 0 ? $" – {missing} media file(s) missing." : ".")
                  + (pending.OriginalPath != null ? " Ctrl+S replaces the project file." : " Save it with Ctrl+S."));
    }

    /// <summary>
    /// Keeps writing over the recovered file and counts its content as what is on disk, so the
    /// next write only happens when the project really changes. <see cref="SetProject"/> dropped
    /// the old copy, so this writes it again (a crash before the next tick loses nothing).
    /// </summary>
    private void AdoptAutosave(string file)
    {
        _autosaveFile = file;
        _autosavedJson = ProjectFile.Serialize(_project, null);
        AutosaveNow();
    }
}
