// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AvsSplice.Automation.Contracts;

namespace AvsSplice.App.Automation;

/// <summary>
/// Background named-pipe listener for the automation endpoint. It only reads/writes pipe
/// messages; every command is marshalled onto the WPF UI thread by <see cref="AutomationService"/>.
/// While listening it publishes a per-instance discovery file containing the session token.
/// </summary>
internal sealed class AutomationServer : IDisposable
{
    private readonly AutomationService _service;
    private readonly string _instancesFolder;
    private readonly string _instanceId;
    private readonly string _pipeName;
    private readonly string _token;
    private readonly byte[] _tokenHash;
    private readonly DateTimeOffset _startedUtc = DateTimeOffset.UtcNow;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly List<NamedPipeServerStream> _connections = [];
    private readonly HashSet<NamedPipeServerStream> _authenticated = [];
    private NamedPipeServerStream? _listener;
    private Task _acceptTask = Task.CompletedTask;
    private string? _projectPath;
    private string _projectTitle;
    private bool _started;
    private bool _disposed;
    private long _lastClientActivityTick;

    public AutomationServer(AutomationService service, string? projectPath, string projectTitle,
        string? instancesFolder = null, string? instanceId = null, string? pipeName = null, string? token = null)
    {
        _service = service;
        _instancesFolder = instancesFolder ?? AutomationDiscoveryStore.DefaultInstancesFolder;
        _instanceId = instanceId ?? $"{Environment.ProcessId}-{Guid.NewGuid():N}";
        _pipeName = pipeName ?? $"AvsSplice.Automation.{Environment.ProcessId}.{Guid.NewGuid():N}";
        _token = token ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(_token));
        _projectPath = projectPath;
        _projectTitle = projectTitle;
    }

    public string InstanceId => _instanceId;
    public string PipeName => _pipeName;
    public string InstancesFolder => _instancesFolder;
    public bool IsListening { get; private set; }
    public int ClientCount { get { lock (_lock) return _authenticated.Count; } }
    public long LastClientActivityTick => Interlocked.Read(ref _lastClientActivityTick);

    public event Action? StatusChanged;

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AutomationServer));
            if (_started) return;
            _started = true;
        }
        Directory.CreateDirectory(_instancesFolder);
        PruneDeadInstances();
        WriteDiscovery();
        IsListening = true;
        _acceptTask = Task.Run(AcceptLoopAsync);
        StatusChanged?.Invoke();
    }

    public void UpdateProject(string? projectPath, string projectTitle)
    {
        lock (_lock)
        {
            if (_projectPath == projectPath && _projectTitle == projectTitle) return;
            _projectPath = projectPath;
            _projectTitle = projectTitle;
        }
        if (!_started) return;
        try { WriteDiscovery(); } catch (Exception ex) { App.Log($"Automation discovery update: {ex.Message}"); }
    }

    private void WriteDiscovery()
    {
        string? path;
        string title;
        lock (_lock) { path = _projectPath; title = _projectTitle; }
        AutomationDiscoveryStore.Write(_instancesFolder, new AutomationDiscoveryInfo
        {
            InstanceId = _instanceId,
            Pid = Environment.ProcessId,
            PipeName = _pipeName,
            AppVersion = AppVersion(),
            ProtocolVersion = AutomationProtocol.Version,
            Token = _token,
            ProjectPath = path,
            ProjectTitle = title,
            StartedUtc = _startedUtc,
        });
    }

    private void PruneDeadInstances()
    {
        foreach (var (file, info) in AutomationDiscoveryStore.ReadAll(_instancesFolder))
        {
            if (info.InstanceId == _instanceId) continue;
            AutomationDiscoveryStore.TryDeleteStaleIfProcessGone(file, info);
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested) App.Log($"Automation listener create: {ex.Message}");
                break;
            }
            lock (_lock) _listener = server;
            try
            {
                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { DisposeListener(server); break; }
            catch (ObjectDisposedException) { DisposeListener(server); break; }
            catch (IOException) { DisposeListener(server); continue; }
            catch (Exception ex)
            {
                App.Log($"Automation accept: {ex.Message}");
                DisposeListener(server);
                continue;
            }

            lock (_lock)
            {
                if (ReferenceEquals(_listener, server)) _listener = null;
                _connections.Add(server);
            }
            _ = Task.Run(() => HandleConnectionAsync(server));
        }
    }

    private void DisposeListener(NamedPipeServerStream server)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_listener, server)) _listener = null;
        }
        try { server.Dispose(); } catch { /* ignore */ }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream stream)
    {
        bool authenticated = false;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                JsonDocument? doc;
                try
                {
                    doc = await AutomationFraming.ReadMessageAsync(stream, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (IOException) { break; }
                catch (InvalidDataException ex)
                {
                    await TrySendFailureAsync(stream, AutomationProtocol.ErrorCodes.InvalidRequest, ex.Message).ConfigureAwait(false);
                    break;
                }
                catch (JsonException ex)
                {
                    await TrySendFailureAsync(stream, AutomationProtocol.ErrorCodes.InvalidRequest, ex.Message).ConfigureAwait(false);
                    break;
                }
                if (doc == null) break;
                using (doc)
                {
                    AutomationRequest? request;
                    try
                    {
                        request = doc.RootElement.Deserialize<AutomationRequest>(AutomationProtocol.Json);
                    }
                    catch (JsonException ex)
                    {
                        await SendAsync(stream, AutomationResponse.Failure("", AutomationProtocol.ErrorCodes.InvalidRequest, ex.Message));
                        break;
                    }
                    if (request == null || string.IsNullOrEmpty(request.Id))
                    {
                        await SendAsync(stream, AutomationResponse.Failure(request?.Id ?? "", AutomationProtocol.ErrorCodes.InvalidRequest, "Request id is required."));
                        break;
                    }

                    AutomationResponse response;
                    if (!authenticated)
                    {
                        response = HandleHello(request);
                        if (response.Ok)
                        {
                            authenticated = true;
                            lock (_lock) _authenticated.Add(stream);
                            Interlocked.Exchange(ref _lastClientActivityTick, Environment.TickCount64);
                            StatusChanged?.Invoke();
                        }
                        await SendAsync(stream, response);
                        if (!authenticated) break;
                        continue;
                    }

                    response = await _service.ExecuteAsync(request.Id, request.Method, request.Params, _cts.Token).ConfigureAwait(false);
                    await SendAsync(stream, response);
                }
            }
        }
        catch (Exception ex)
        {
            App.Log($"Automation connection: {ex.Message}");
        }
        finally
        {
            bool wasAuth = authenticated;
            lock (_lock)
            {
                _connections.Remove(stream);
                if (_authenticated.Remove(stream)) wasAuth = true;
            }
            try { stream.Dispose(); } catch { /* ignore */ }
            if (wasAuth)
            {
                Interlocked.Exchange(ref _lastClientActivityTick, Environment.TickCount64);
                StatusChanged?.Invoke();
            }
        }
    }

    private AutomationResponse HandleHello(AutomationRequest request)
    {
        HelloParams? hello;
        try
        {
            hello = request.Params is { } p
                ? p.Deserialize<HelloParams>(AutomationProtocol.Json)
                : null;
        }
        catch (JsonException)
        {
            hello = null;
        }
        if (hello == null)
            return AutomationResponse.Failure(request.Id, AutomationProtocol.ErrorCodes.HandshakeFailed, "Missing hello parameters.");
        if (hello.ProtocolVersion != AutomationProtocol.Version)
            return AutomationResponse.Failure(request.Id, AutomationProtocol.ErrorCodes.IncompatibleProtocol,
                $"Automation protocol {hello.ProtocolVersion} is not supported (app uses {AutomationProtocol.Version}).",
                new { supported = AutomationProtocol.Version, received = hello.ProtocolVersion });
        byte[] supplied = SHA256.HashData(Encoding.UTF8.GetBytes(hello.Token ?? ""));
        if (!CryptographicOperations.FixedTimeEquals(supplied, _tokenHash))
            return AutomationResponse.Failure(request.Id, AutomationProtocol.ErrorCodes.HandshakeFailed,
                "The session token does not match this app instance.");

        string? path;
        string title;
        lock (_lock) { path = _projectPath; title = _projectTitle; }
        return AutomationResponse.Success(request.Id, new HelloResult
        {
            ProtocolVersion = AutomationProtocol.Version,
            AppVersion = AppVersion(),
            InstanceId = _instanceId,
            Pid = Environment.ProcessId,
            ProjectPath = path,
            ProjectTitle = title,
        });
    }

    private static Task SendAsync(Stream stream, AutomationResponse response) =>
        AutomationFraming.WriteMessageAsync(stream, response);

    private async Task TrySendFailureAsync(Stream stream, string code, string message)
    {
        try
        {
            await AutomationFraming.WriteMessageAsync(stream,
                AutomationResponse.Failure("", code, message), _cts.Token).ConfigureAwait(false);
        }
        catch { /* peer may already be gone */ }
    }

    private static string AppVersion() =>
        typeof(AutomationServer).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public void Dispose()
    {
        bool wasStarted;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            wasStarted = _started;
            _started = false;
        }
        IsListening = false;
        try { _cts.Cancel(); } catch { /* ignore */ }
        List<NamedPipeServerStream> toClose;
        lock (_lock)
        {
            toClose = _connections.ToList();
            _connections.Clear();
            _authenticated.Clear();
            if (_listener != null) { toClose.Add(_listener); _listener = null; }
        }
        foreach (var stream in toClose)
        {
            try { stream.Dispose(); } catch { /* ignore */ }
        }
        try { _acceptTask.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        if (wasStarted) AutomationDiscoveryStore.Delete(_instancesFolder, _instanceId);
        StatusChanged?.Invoke();
    }
}
