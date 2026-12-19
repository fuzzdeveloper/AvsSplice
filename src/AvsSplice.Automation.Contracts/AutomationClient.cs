// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO.Pipes;
using System.Text.Json;

namespace AvsSplice.Automation.Contracts;

public sealed class AutomationClientException : Exception
{
    public string Code { get; }
    public JsonElement? Details { get; }

    public AutomationClientException(string code, string message, JsonElement? details = null) : base(message)
    {
        Code = code;
        Details = details;
    }
}

/// <summary>Connects to one app instance's named pipe, performs the handshake and sends commands.</summary>
public sealed class AutomationClient : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private int _nextId;

    private AutomationClient(NamedPipeClientStream pipe) => _pipe = pipe;

    public HelloResult Hello { get; private set; } = new();

    public static async Task<AutomationClient> ConnectAsync(
        AutomationDiscoveryInfo info, TimeSpan? timeout = null, string clientName = "AvsSplice.Mcp",
        CancellationToken cancellationToken = default)
    {
        var pipe = new NamedPipeClientStream(".", info.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            int ms = (int)Math.Clamp((timeout ?? TimeSpan.FromSeconds(3)).TotalMilliseconds, 1, 30000);
            await pipe.ConnectAsync(ms, cancellationToken).ConfigureAwait(false);
            var client = new AutomationClient(pipe);
            var response = await client.SendRequestAsync(AutomationProtocol.Methods.Hello, new HelloParams
            {
                ProtocolVersion = AutomationProtocol.Version,
                Token = info.Token,
                ClientName = clientName,
            }, cancellationToken).ConfigureAwait(false);
            if (!response.Ok)
                throw new AutomationClientException(
                    response.Error?.Code ?? AutomationProtocol.ErrorCodes.HandshakeFailed,
                    response.Error?.Message ?? "Handshake refused.");
            if (response.Data is { } data)
            {
                client.Hello = JsonSerializer.Deserialize<HelloResult>(data.GetRawText(), AutomationProtocol.Json) ?? new HelloResult();
                if (client.Hello.ProtocolVersion != AutomationProtocol.Version)
                    throw new AutomationClientException(AutomationProtocol.ErrorCodes.IncompatibleProtocol,
                        $"App protocol {client.Hello.ProtocolVersion} != bridge protocol {AutomationProtocol.Version}.");
            }
            return client;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public async Task<AutomationResponse> SendRequestAsync(string method, object? parameters = null,
        CancellationToken cancellationToken = default)
    {
        string id = (++_nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var request = new AutomationRequest
        {
            Id = id,
            Method = method,
            Params = parameters == null ? null : JsonSerializer.SerializeToElement(parameters, AutomationProtocol.Json),
        };
        await AutomationFraming.WriteMessageAsync(_pipe, request, cancellationToken).ConfigureAwait(false);
        using var doc = await AutomationFraming.ReadMessageAsync(_pipe, cancellationToken).ConfigureAwait(false)
            ?? throw new AutomationClientException(AutomationProtocol.ErrorCodes.Unavailable, "The app closed the connection.");
        var response = JsonSerializer.Deserialize<AutomationResponse>(doc.RootElement.GetRawText(), AutomationProtocol.Json)
            ?? throw new AutomationClientException(AutomationProtocol.ErrorCodes.Unavailable, "Empty response.");
        if (response.Id != id)
            throw new AutomationClientException(AutomationProtocol.ErrorCodes.Unavailable, "Response correlation id did not match.");
        return response;
    }

    public void Dispose() => _pipe.Dispose();
}
