// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App;

namespace AvsSplice.Tests;

/// <summary>
/// Startup cleanup of session folders: a killed app never deletes <c>%TEMP%\AvsSplice\&lt;pid&gt;</c>,
/// so the next start removes the ones whose process is gone and leaves the rest alone.
/// </summary>
public class TempDirsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avas-tempdirs-" + Guid.NewGuid().ToString("N"));

    public TempDirsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private string Dir(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "timeline.avs"), "Return last");
        return path;
    }

    [Fact]
    public void PruneDeletesOnlyFoldersOfGoneProcesses()
    {
        string stale = Dir("12345");
        string running = Dir("23456");
        string current = Dir(Environment.ProcessId.ToString());
        string notAPid = Dir("scratch");

        TempDirs.PruneStaleSessions(_root, Environment.ProcessId, pid => pid == 23456);

        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(running));
        Assert.True(Directory.Exists(current));   // never deletes its own folder
        Assert.True(Directory.Exists(notAPid));   // only pid-shaped folders are candidates
    }

    [Fact]
    public void PruneToleratesAMissingRoot()
    {
        string missing = Path.Combine(_root, "not-there");
        TempDirs.PruneStaleSessions(missing, Environment.ProcessId, _ => false);
    }

    [Fact]
    public void IsProcessRunningKnowsItselfAndRejectsImpossibleIds()
    {
        Assert.True(TempDirs.IsProcessRunning(Environment.ProcessId));
        Assert.False(TempDirs.IsProcessRunning(int.MaxValue - 3)); // not a multiple of 4: never a real PID
    }
}
