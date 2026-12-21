// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Security.Cryptography;
using System.Text;
using AvsSplice.Core.Media;

namespace AvsSplice.App.Preview;

/// <summary>
/// Asynchronous bounded cache of <see cref="AudioFeatures"/> for media files and generated AviSynth
/// timeline/group scripts. Keyed by file identity (path + length + write time) or SHA-256 script hash.
/// </summary>
internal sealed class AudioAnalysisCache : IDisposable
{
    private const int MaxEntries = 32;

    private readonly string _tempDir;
    private readonly Func<string?> _ffmpegPath;
    private readonly SemaphoreSlim _concurrency = new(2, 2);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, AudioFeatures> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private readonly Dictionary<string, Task<(AudioFeatures? Features, string? Error)>> _inFlight = new(StringComparer.Ordinal);
    private bool _disposed;

    public AudioAnalysisCache(string tempDir, Func<string?> ffmpegPath)
    {
        _tempDir = tempDir;
        _ffmpegPath = ffmpegPath;
    }

    public Task<(AudioFeatures? Features, string? Error)> GetMediaFeaturesAsync(
        string path, bool isAviSynthScript, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromResult<(AudioFeatures?, string?)>((null, "Audio analysis cache is disposed."));
        string? ffmpeg = _ffmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
            return Task.FromResult<(AudioFeatures?, string?)>((null, "ffmpeg.exe was not found. Configure it in File → Options."));
        string? key = FileCacheKey(path);
        if (key == null)
            return Task.FromResult<(AudioFeatures?, string?)>((null, $"Media file not found: {path}"));

        return GetOrExtractAsync(key, token => AudioAnalysisExtractor.ExtractAsync(ffmpeg, path, isAviSynthScript, token), ct);
    }

    public Task<(AudioFeatures? Features, string? Error)> GetScriptFeaturesAsync(
        string scriptText, string tag, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromResult<(AudioFeatures?, string?)>((null, "Audio analysis cache is disposed."));
        string? ffmpeg = _ffmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
            return Task.FromResult<(AudioFeatures?, string?)>((null, "ffmpeg.exe was not found. Configure it in File → Options."));

        string key = "script:" + HashText(scriptText);
        return GetOrExtractAsync(key, async token =>
        {
            string dir = Path.Combine(_tempDir, "audio-analysis");
            Directory.CreateDirectory(dir);
            string scriptPath = Path.Combine(dir, $"analyze_{tag}_{Guid.NewGuid():N}.avs");
            try
            {
                await File.WriteAllTextAsync(scriptPath, scriptText, token).ConfigureAwait(false);
                return await AudioAnalysisExtractor.ExtractAsync(ffmpeg, scriptPath, isAviSynthScript: true, token)
                    .ConfigureAwait(false);
            }
            finally
            {
                try { File.Delete(scriptPath); } catch { /* cleaned on exit */ }
            }
        }, ct);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _lru.Clear();
        }
    }

    private async Task<(AudioFeatures? Features, string? Error)> GetOrExtractAsync(
        string key,
        Func<CancellationToken, Task<(AudioFeatures? Features, string? Error)>> extract,
        CancellationToken ct)
    {
        Task<(AudioFeatures? Features, string? Error)> task;
        bool startedHere = false;

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached))
            {
                TouchLru(key);
                return (cached, null);
            }
            if (!_inFlight.TryGetValue(key, out task!))
            {
                task = RunExtractionAsync(key, extract);
                _inFlight[key] = task;
                startedHere = true;
            }
        }

        _ = startedHere;
        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<(AudioFeatures? Features, string? Error)> RunExtractionAsync(
        string key,
        Func<CancellationToken, Task<(AudioFeatures? Features, string? Error)>> extract)
    {
        try
        {
            await _concurrency.WaitAsync(_disposeCts.Token).ConfigureAwait(false);
            try
            {
                var result = await extract(_disposeCts.Token).ConfigureAwait(false);
                if (result.Features != null && !_disposeCts.IsCancellationRequested)
                {
                    lock (_gate)
                    {
                        _cache[key] = result.Features;
                        TouchLru(key);
                        while (_cache.Count > MaxEntries && _lru.First is { } oldest)
                        {
                            _lru.RemoveFirst();
                            _cache.Remove(oldest.Value);
                        }
                    }
                }
                return result;
            }
            finally
            {
                _concurrency.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return (null, "Audio analysis was cancelled.");
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
        finally
        {
            lock (_gate) _inFlight.Remove(key);
        }
    }

    private void TouchLru(string key)
    {
        var node = _lru.Find(key);
        if (node != null) _lru.Remove(node);
        _lru.AddLast(key);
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
