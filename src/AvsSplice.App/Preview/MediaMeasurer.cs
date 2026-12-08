// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.FrameServer;

namespace AvsSplice.App.Preview;

/// <summary>
/// Opens scripts in a dedicated host process just to read their exact frame count
/// (this is also when the selected decoder indexes a new file). Requests run one at a time.
/// </summary>
internal sealed class MediaMeasurer : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FrameServerClient? _client;
    private bool _disposed;

    public async Task<ScriptInfo> MeasureAsync(string scriptPath, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_client == null || !_client.IsAlive)
                {
                    _client?.Dispose();
                    _client = FrameServerClient.Start();
                }
                try
                {
                    var info = _client.Open(scriptPath);
                    _client.Close();
                    return info;
                }
                catch (HostCrashedException)
                {
                    _client.Dispose();
                    _client = null;
                    throw;
                }
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        var c = _client;
        _client = null;
        c?.Abort();
        c?.Dispose();
    }
}
