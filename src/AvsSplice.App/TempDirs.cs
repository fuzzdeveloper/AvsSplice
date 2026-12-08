// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace AvsSplice.App;

/// <summary>
/// Session folders under <c>%TEMP%\AvsSplice\&lt;pid&gt;</c>: the app deletes its own on a clean close
/// (<see cref="MainWindow"/>) but a crash or taskkill leaves it behind, so startup removes folders
/// whose process is gone. Only the app ever writes here, so anything stale is safe to delete.
/// </summary>
internal static class TempDirs
{
    /// <summary>The parent of every session folder; created on demand by the app.</summary>
    public static string Root => Path.Combine(Path.GetTempPath(), "AvsSplice");

    /// <summary>
    /// Deletes session folders whose numeric name is not <paramref name="currentPid"/> and whose
    /// process <paramref name="isRunning"/> reports as gone. Failed deletions (a file still in use,
    /// another user's folder) are ignored: they are retried on the next start.
    /// </summary>
    public static void PruneStaleSessions(string root, int currentPid, Func<int, bool> isRunning)
    {
        // Snapshot the list first: a temp cleaner (or another instance) may remove the root or a
        // session folder while this runs.
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); } catch { return; }
        foreach (string dir in dirs)
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) continue;
            if (pid == currentPid || isRunning(pid)) continue;
            try { Directory.Delete(dir, true); } catch { /* in use or already gone */ }
        }
    }

    /// <summary>True when a process with this id exists; unknown/denied counts as running (keep the folder).</summary>
    public static bool IsProcessRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; } // no such process
        catch { return true; }                      // cannot tell: leave it alone
    }
}
