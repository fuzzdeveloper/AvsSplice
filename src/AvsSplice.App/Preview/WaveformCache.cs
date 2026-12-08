// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Preview;

/// <summary>
/// Asynchronous cache of downsampled audio waveforms for media items and collapsed groups.
/// Media waveforms are keyed by file path + length + last-write time; group waveforms are
/// keyed by the SHA-256 hash of the group's generated AviSynth script (so any edit inside the
/// group invalidates and recomputes its waveform while external trims/volume/fades on the
/// collapsed clip reuse the cached peaks).
/// </summary>
internal sealed class WaveformCache : IDisposable
{
    private readonly string _tempDir;
    private readonly Func<string?> _ffmpegPath;
    private readonly Func<GeneratorOptions> _generatorOptions;
    private readonly Action _onUpdated;
    private readonly Func<string>? _workingDirectory;
    private readonly SemaphoreSlim _concurrency = new(2, 2);
    private readonly CancellationTokenSource _disposeCts = new();

    private readonly ConcurrentDictionary<string, WaveformData?> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _groupKeys = new(StringComparer.Ordinal);

    // Lightweight per-group signature cache so OnRender doesn't regenerate scripts every frame.
    private readonly object _groupStateLock = new();
    private Project? _syncedProject;
    private readonly Dictionary<string, string> _groupScriptHashes = new(StringComparer.Ordinal);
    private bool _disposed;

    public WaveformCache(string tempDir, Func<string?> ffmpegPath, Func<GeneratorOptions> generatorOptions, Action onUpdated,
        Func<string>? workingDirectory = null)
    {
        _tempDir = tempDir;
        _ffmpegPath = ffmpegPath;
        _generatorOptions = generatorOptions;
        _onUpdated = onUpdated;
        _workingDirectory = workingDirectory;
    }

    /// <summary>
    /// Returns the cached waveform for a media item (taking audio replacement into account),
    /// or null if the item has no audio or is still being extracted.
    /// </summary>
    public WaveformData? GetMediaWaveform(Project project, MediaItem media)
    {
        if (_disposed) return null;
        var source = ResolveAudioMedia(project, media);
        if (source == null) return null;

        string? key = FileCacheKey(source.Path);
        if (key == null) return null;
        if (_cache.TryGetValue(key, out var existing)) return existing;

        StartMediaExtraction(key, source.Path, source.IsScript);
        return null;
    }

    /// <summary>
    /// Returns the cached waveform for a collapsed group (keyed by its last-synced script),
    /// or null if the group has no audible audio or is still being extracted.
    /// </summary>
    public WaveformData? GetGroupWaveform(Project project, Group group)
    {
        if (_disposed) return null;
        string? hash;
        lock (_groupStateLock)
        {
            if (!ReferenceEquals(_syncedProject, project) || !_groupScriptHashes.TryGetValue(group.Id, out hash))
                return null;
        }
        if (hash.Length == 0) return null; // known silent / invalid
        return _cache.TryGetValue(hash, out var data) ? data : null;
    }

    /// <summary>
    /// Resolves which media supplies audio for <paramref name="media"/> (a replacement if valid,
    /// else the item itself if it has an audio track). Returns null for images or silent videos.
    /// </summary>
    internal static MediaItem? ResolveAudioMedia(Project project, MediaItem media)
    {
        if (media.Kind == MediaKind.Image) return null;
        if (media.Kind == MediaKind.Video && media.AudioReplacementId is { } repId)
        {
            if (project.FindMedia(repId) is { } rep && MediaHasAudio(rep)) return rep;
        }
        return MediaHasAudio(media) ? media : null;
    }

    internal static bool MediaHasAudio(MediaItem media) =>
        media.Kind == MediaKind.Audio || (media.Kind == MediaKind.Video && media.Info?.HasAudio == true);

    /// <summary>
    /// True if any video or audio clip anywhere inside <paramref name="group"/> (recursing into
    /// nested groups) has an audio stream. Used to skip running ffmpeg on completely silent groups.
    /// </summary>
    internal static bool GroupHasAnyAudio(Project project, Group group)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool Visit(Timeline tl)
        {
            foreach (var a in tl.Audio)
                if (project.FindMedia(a.MediaId) is { } m && MediaHasAudio(m)) return true;
            foreach (var seg in tl.Main)
            {
                if (seg.IsEmpty) continue;
                if (seg.IsGroup)
                {
                    if (seg.GroupId is { } gid && visited.Add(gid) && project.FindGroup(gid) is { } nested && Visit(nested.Content))
                        return true;
                }
                else if (project.FindMedia(seg.MediaId) is { } m && ResolveAudioMedia(project, m) != null)
                {
                    return true;
                }
            }
            return false;
        }
        visited.Add(group.Id);
        return Visit(group.Content);
    }

    /// <summary>
    /// Schedules waveform extraction for every media item and collapsed group visible in the
    /// given timeline (and updates group script hashes so edits inside groups refresh their
    /// parent waveform). Safe to call on every project/context change.
    /// </summary>
    public void SyncTimeline(Project project, Timeline timeline)
    {
        if (_disposed) return;

        // Pre-warm media items referenced on this timeline (video + audio lanes).
        foreach (var seg in timeline.Main)
        {
            if (seg.IsEmpty || seg.IsGroup) continue;
            if (project.FindMedia(seg.MediaId) is { } m)
                _ = GetMediaWaveform(project, m);
        }
        foreach (var a in timeline.Audio)
        {
            if (project.FindMedia(a.MediaId) is { } m)
                _ = GetMediaWaveform(project, m);
        }

        // Compute group script hashes for collapsed groups on this timeline.
        var opts = _generatorOptions();
        var pendingGroups = new List<(string GroupId, string Hash, string Script)>();
        var nextHashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var seg in timeline.Main)
        {
            if (!seg.IsGroup || seg.GroupId is not { } gid || nextHashes.ContainsKey(gid)) continue;
            var group = project.FindGroup(gid);
            if (group == null || !GroupHasAnyAudio(project, group))
            {
                nextHashes[gid] = "";
                continue;
            }
            var generated = ScriptGenerator.GenerateGroup(project, group, opts);
            if (generated.FrameCount <= 0 || generated.Errors.Count > 0)
            {
                nextHashes[gid] = "";
                continue;
            }
            // ffmpeg imports this script from our temp folder. Import changes AviSynth's
            // working directory, so explicitly restore the same base as preview/export before
            // project code (and item code) resolves relative plugins or media paths.
            string workingDir = _workingDirectory?.Invoke()
                ?? (project.Media.FirstOrDefault() is { } first ? Path.GetDirectoryName(first.Path) : null)
                ?? Environment.CurrentDirectory;
            string script = $"SetWorkingDir({AvsSyntax.Quote(workingDir)})\n" + generated.Text;
            string hash = "grp:" + HashText(script);
            nextHashes[gid] = hash;
            if (!_cache.ContainsKey(hash))
                pendingGroups.Add((gid, hash, script));
        }

        lock (_groupStateLock)
        {
            if (!ReferenceEquals(_syncedProject, project))
            {
                _syncedProject = project;
                _groupScriptHashes.Clear();
            }
            foreach (var (gid, hash) in nextHashes)
                _groupScriptHashes[gid] = hash;
        }

        foreach (var (gid, hash, script) in pendingGroups)
            StartGroupExtraction(gid, hash, script);
    }

    /// <summary>Clears cached waveforms (e.g. when the ffmpeg path changes in Options).</summary>
    public void Clear()
    {
        _cache.Clear();
        lock (_groupStateLock) _groupScriptHashes.Clear();
    }

    private void StartMediaExtraction(string key, string path, bool isScript)
    {
        string? ffmpeg = _ffmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg) || !File.Exists(path)) return;
        if (!_inFlight.TryAdd(key, 0)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await _concurrency.WaitAsync(_disposeCts.Token);
                try
                {
                    var data = await WaveformExtractor.ExtractAsync(ffmpeg, path, isScript, _disposeCts.Token);
                    if (!_disposeCts.IsCancellationRequested)
                    {
                        _cache[key] = data is { HasSignal: true } ? data : null;
                        _onUpdated();
                    }
                }
                finally
                {
                    _concurrency.Release();
                }
            }
            catch (OperationCanceledException) { }
            catch { /* non-fatal: clip simply shows no waveform */ }
            finally
            {
                _inFlight.TryRemove(key, out _);
            }
        });
    }

    private void StartGroupExtraction(string groupId, string hash, string scriptText)
    {
        string? ffmpeg = _ffmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return;
        if (!_inFlight.TryAdd(hash, 0)) return;
        _groupKeys[groupId] = hash;

        _ = Task.Run(async () =>
        {
            string scriptPath = Path.Combine(_tempDir, $"wave_{groupId}_{Guid.NewGuid():N}.avs");
            try
            {
                await _concurrency.WaitAsync(_disposeCts.Token);
                try
                {
                    // Skip if a newer script superseded this group while waiting for a slot.
                    if (_groupKeys.TryGetValue(groupId, out var latest) && latest != hash) return;
                    Directory.CreateDirectory(_tempDir);
                    await File.WriteAllTextAsync(scriptPath, scriptText, _disposeCts.Token);
                    var data = await WaveformExtractor.ExtractAsync(ffmpeg, scriptPath, isAviSynthScript: true, _disposeCts.Token);
                    if (!_disposeCts.IsCancellationRequested)
                    {
                        _cache[hash] = data is { HasSignal: true } ? data : null;
                        _onUpdated();
                    }
                }
                finally
                {
                    _concurrency.Release();
                }
            }
            catch (OperationCanceledException) { }
            catch { /* non-fatal */ }
            finally
            {
                _inFlight.TryRemove(hash, out _);
                try { File.Delete(scriptPath); } catch { /* cleaned on exit */ }
            }
        });
    }

    private static string? FileCacheKey(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            return $"file:{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return null;
        }
    }

    private static string HashText(string text)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        _concurrency.Dispose();
    }
}
