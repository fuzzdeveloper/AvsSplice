// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using System.Text.Json.Serialization;

namespace AvsSplice.Automation.Contracts;

/// <summary>Wire contract between the running editor and clients such as the MCP bridge.</summary>
public static class AutomationProtocol
{
    /// <summary>Bumped whenever the command methods, DTO shapes or framing change incompatibly.</summary>
    public const int Version = 1;

    public const string AppName = "AvsSplice";

    public static class Methods
    {
        public const string Hello = "hello";
        public const string GetState = "get_state";
        public const string GetProject = "get_project";
        public const string DescribeOperations = "describe_operations";
        public const string ValidateScript = "validate_script";
        public const string GetScript = "get_script";
        public const string CaptureFrame = "capture_frame";
        public const string SetView = "set_view";
        public const string ApplyOperations = "apply_operations";
        public const string Undo = "undo";
        public const string Redo = "redo";
        public const string SelectItems = "select_items";
        public const string SetPlayhead = "set_playhead";
        public const string OpenGroup = "open_group";
        public const string CloseGroup = "close_group";
        public const string ProjectNew = "project_new";
        public const string ProjectOpen = "project_open";
        public const string ProjectSave = "project_save";
        public const string ProjectSaveAs = "project_save_as";
        public const string MediaImport = "media_import";
        public const string MediaRefresh = "media_refresh";
        public const string MediaRelink = "media_relink";
        public const string MediaRemove = "media_remove";
        public const string MediaSetAudioReplacement = "media_set_audio_replacement";
        public const string JobStatus = "job_status";
        public const string JobCancel = "job_cancel";
        public const string ExportOptions = "export_options";
        public const string ExportStart = "export_start";
        public const string AnalyzeBeats = "analyze_beats";
        public const string GetAudioEnvelope = "get_audio_envelope";
    }

    public static class ErrorCodes
    {
        public const string InvalidRequest = "invalidRequest";
        public const string InvalidParams = "invalidParams";
        public const string UnknownMethod = "unknownMethod";
        public const string HandshakeFailed = "handshakeFailed";
        public const string IncompatibleProtocol = "incompatibleProtocol";
        public const string BlockedByDialog = "blockedByDialog";
        public const string InvalidState = "invalidState";
        public const string TimelineNotFound = "timelineNotFound";
        public const string NoFrames = "noFrames";
        public const string ScriptError = "scriptError";
        public const string CaptureFailed = "captureFailed";
        public const string Unavailable = "unavailable";
        public const string OperationFailed = "operationFailed";
        public const string RevisionMismatch = "revisionMismatch";
        public const string ProjectDirty = "projectDirty";
        public const string TargetExists = "targetExists";
        public const string FileNotFound = "fileNotFound";
        public const string ProjectLoadFailed = "projectLoadFailed";
        public const string ItemNotFound = "itemNotFound";
        public const string InternalError = "internalError";
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static readonly JsonSerializerOptions JsonIndented = new(Json)
    {
        WriteIndented = true,
    };
}

/// <summary>Length-prefixed UTF-8 JSON messages (little-endian int32 length, then JSON).</summary>
public static class AutomationFraming
{
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    public static void WriteMessage(Stream stream, object message)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, AutomationProtocol.Json);
        if (payload.Length > MaxMessageBytes) throw new InvalidDataException("Message too large.");
        Span<byte> header = stackalloc byte[4];
        BitConverter.TryWriteBytes(header, payload.Length);
        stream.Write(header);
        stream.Write(payload);
        stream.Flush();
    }

    public static async Task WriteMessageAsync(Stream stream, object message, CancellationToken cancellationToken = default)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, AutomationProtocol.Json);
        if (payload.Length > MaxMessageBytes) throw new InvalidDataException("Message too large.");
        byte[] header = BitConverter.GetBytes(payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one message; returns null on a clean end of stream. The caller owns the returned document.</summary>
    public static JsonDocument? ReadMessage(Stream stream)
    {
        byte[] header = new byte[4];
        if (!ReadExactly(stream, header)) return null;
        int length = BitConverter.ToInt32(header);
        if (length < 0 || length > MaxMessageBytes) throw new InvalidDataException($"Bad message length {length}.");
        byte[] payload = new byte[length];
        if (!ReadExactly(stream, payload)) return null;
        return JsonDocument.Parse(payload);
    }

    public static async Task<JsonDocument?> ReadMessageAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        int read = 0;
        while (read < header.Length)
        {
            int n = await stream.ReadAsync(header.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0) return read == 0 ? null : throw new EndOfStreamException();
            read += n;
        }
        int length = BitConverter.ToInt32(header);
        if (length < 0 || length > MaxMessageBytes) throw new InvalidDataException($"Bad message length {length}.");
        byte[] payload = new byte[length];
        read = 0;
        while (read < payload.Length)
        {
            int n = await stream.ReadAsync(payload.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return JsonDocument.Parse(payload);
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer[read..]);
            if (n == 0) return read == 0 ? false : throw new EndOfStreamException();
            read += n;
        }
        return true;
    }
}

public sealed class AutomationError
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public JsonElement? Details { get; set; }
}

public sealed class AutomationRequest
{
    public string Id { get; set; } = "";
    public string Method { get; set; } = "";
    public JsonElement? Params { get; set; }
}

public sealed class AutomationResponse
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Data { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AutomationError? Error { get; set; }

    public static AutomationResponse Success(string id, object? data = null) => new()
    {
        Id = id,
        Ok = true,
        Data = data == null ? null : JsonSerializer.SerializeToElement(data, AutomationProtocol.Json),
    };

    public static AutomationResponse SuccessElement(string id, JsonElement data) => new()
    {
        Id = id,
        Ok = true,
        Data = data,
    };

    public static AutomationResponse Failure(string id, string code, string message, object? details = null) => new()
    {
        Id = id,
        Ok = false,
        Error = new AutomationError
        {
            Code = code,
            Message = message,
            Details = details == null ? null : JsonSerializer.SerializeToElement(details, AutomationProtocol.Json),
        },
    };
}

public sealed class HelloParams
{
    public int ProtocolVersion { get; set; }
    public string Token { get; set; } = "";
    public string? ClientName { get; set; }
}

public sealed class HelloResult
{
    public int ProtocolVersion { get; set; }
    public string AppVersion { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int Pid { get; set; }
    public string? ProjectPath { get; set; }
    public string ProjectTitle { get; set; } = "";
}
