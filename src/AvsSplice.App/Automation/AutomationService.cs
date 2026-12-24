// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using System.Windows.Threading;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core.Media;

namespace AvsSplice.App.Automation;

internal sealed class AutomationCommandException : Exception
{
    public string Code { get; }
    public object? Details { get; }

    public AutomationCommandException(string code, string message, object? details = null) : base(message)
    {
        Code = code;
        Details = details;
    }
}

/// <summary>Serialises automation commands onto the WPF UI thread and adapts them to MainWindow.</summary>
internal sealed class AutomationService
{
    private readonly MainWindow _window;

    public AutomationService(MainWindow window) => _window = window;

    public Task<AutomationResponse> ExecuteAsync(string requestId, string method, JsonElement? parameters,
        CancellationToken cancellationToken = default)
    {
        if (_window.Dispatcher.HasShutdownStarted || _window.Dispatcher.HasShutdownFinished)
            return Task.FromResult(AutomationResponse.Failure(requestId, AutomationProtocol.ErrorCodes.Unavailable,
                "The editor is closing."));

        return RunOnUiThreadAsync(async () =>
        {
            try
            {
                var data = await DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(true);
                return AutomationResponse.SuccessElement(requestId, data);
            }
            catch (AutomationCommandException ex)
            {
                return AutomationResponse.Failure(requestId, ex.Code, ex.Message, ex.Details);
            }
            catch (JsonException ex)
            {
                return AutomationResponse.Failure(requestId, AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
            }
            catch (Exception ex)
            {
                App.Log($"Automation command {method}: {ex}");
                return AutomationResponse.Failure(requestId, AutomationProtocol.ErrorCodes.InternalError, ex.Message);
            }
        });
    }

    private Task<AutomationResponse> RunOnUiThreadAsync(Func<Task<AutomationResponse>> action)
    {
        if (_window.Dispatcher.CheckAccess()) return action();
        var tcs = new TaskCompletionSource<AutomationResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var operation = _window.Dispatcher.InvokeAsync(async () =>
            {
                try { tcs.TrySetResult(await action().ConfigureAwait(true)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }, DispatcherPriority.Normal);
            operation.Task.ContinueWith(t =>
            {
                if (t.IsFaulted) tcs.TrySetException(t.Exception!);
                else if (t.IsCanceled) tcs.TrySetCanceled();
            }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        return tcs.Task;
    }

    private async Task<JsonElement> DispatchAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case AutomationProtocol.Methods.GetState:
            {
                var p = ParamsObject(parameters);
                RejectUnknownParams(p, "include");
                List<string>? include = null;
                if (TryProperty(p, "include", out var inc))
                {
                    if (inc.ValueKind == JsonValueKind.Null) include = null;
                    else if (inc.ValueKind == JsonValueKind.Array)
                    {
                        include = new List<string>();
                        foreach (var item in inc.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.String)
                                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, "include entries must be strings.");
                            include.Add(item.GetString()!);
                        }
                    }
                    else throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, "include must be an array of section names.");
                }
                return ToElement(await _window.AutomationGetStateAsync(include?.ToArray()).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.GetProject:
                RejectUnknownParams(parameters);
                return _window.AutomationGetProjectJson();
            case AutomationProtocol.Methods.DescribeOperations:
            {
                RejectUnknownParams(parameters, "category", "operation", "compact", "includeCommon");
                string? category = OptionalString(parameters, "category");
                if (category != null)
                {
                    string norm = category.Trim().ToLowerInvariant();
                    if (norm is not ("project" or "main" or "overlay" or "text" or "audio" or "motion"))
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                            $"Unknown operation category '{category}'. Use project, main, overlay, text, audio or motion.");
                    category = norm;
                }
                string? operation = OptionalString(parameters, "operation");
                if (operation != null)
                {
                    operation = operation.Trim();
                    if (operation.Length == 0)
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                            "operation must not be empty.");
                }
                bool compact = OptionalBool(parameters, "compact") ?? false;
                bool? includeCommon = OptionalBool(parameters, "includeCommon");
                var catalog = OperationCatalog.Describe(category, operation, compact, includeCommon);
                if (operation != null && catalog.Operations.Count == 0)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        category == null
                            ? $"Unknown operation '{operation}'."
                            : $"Operation '{operation}' was not found in category '{category}'.");
                return ToElement(catalog);
            }
            case AutomationProtocol.Methods.ValidateScript:
            {
                RejectUnknownParams(parameters, "timelineId");
                return ToElement(_window.AutomationValidate(OptionalString(parameters, "timelineId")));
            }
            case AutomationProtocol.Methods.GetScript:
            {
                RejectUnknownParams(parameters, "timelineId", "offset", "limit");
                string? timelineId = OptionalString(parameters, "timelineId");
                int offset = OptionalInt(parameters, "offset", 0, minimum: 0);
                int limit = OptionalInt(parameters, "limit", 0, minimum: 0);
                return ToElement(_window.AutomationGetScript(timelineId, offset, limit));
            }
            case AutomationProtocol.Methods.CaptureFrame:
            {
                var p = ParamsObject(parameters);
                RejectUnknownParams(p, "frame", "timelineId", "maxWidth", "includeImage");
                int? frame = null;
                if (TryProperty(p, "frame", out var fr) && fr.ValueKind != JsonValueKind.Null)
                {
                    if (fr.ValueKind != JsonValueKind.Number || !fr.TryGetInt32(out int f))
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, "frame must be an integer.");
                    if (f < 0)
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, "frame must be >= 0.");
                    frame = f;
                }
                string? timelineId = OptionalString(parameters, "timelineId");
                int maxWidth = OptionalInt(parameters, "maxWidth", 0, minimum: 0);
                // includeImage is a bridge-side presentation choice; accepted and ignored here.
                var result = await _window.AutomationCaptureFrameAsync(frame, timelineId, maxWidth, cancellationToken).ConfigureAwait(true);
                return ToElement(result);
            }
            case AutomationProtocol.Methods.SetView:
            {
                RejectUnknownParams(parameters, "tab", "simpleMode");
                string? tab = OptionalString(parameters, "tab");
                bool? simpleMode = OptionalBool(parameters, "simpleMode");
                if (tab == null && simpleMode == null)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, "Provide tab and/or simpleMode.");
                if (tab != null && tab is not ("preview" or "script" or "source"))
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "tab must be preview, script or source.");
                return ToElement(_window.AutomationSetView(tab, simpleMode));
            }
            case AutomationProtocol.Methods.ApplyOperations:
            {
                RejectUnknownParams(parameters, "operations", "timelineId", "label", "atomic", "dryRun", "ifRevision");
                if (!TryProperty(parameters, "operations", out var operations) || operations.ValueKind == JsonValueKind.Null)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "operations is required and must be an array.");
                string? timelineId = OptionalString(parameters, "timelineId");
                string? label = OptionalString(parameters, "label");
                bool atomic = OptionalBool(parameters, "atomic") ?? true;
                bool dryRun = OptionalBool(parameters, "dryRun") ?? false;
                long? ifRevision = OptionalLong(parameters, "ifRevision");
                return ToElement(await _window.AutomationApplyOperationsAsync(operations.Clone(), timelineId, label,
                    atomic, dryRun, ifRevision, cancellationToken).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.Undo:
            {
                RejectUnknownParams(parameters, "ifRevision");
                long? ifRevision = OptionalLong(parameters, "ifRevision");
                return ToElement(await _window.AutomationUndoRedoAsync(redo: false, ifRevision).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.Redo:
            {
                RejectUnknownParams(parameters, "ifRevision");
                long? ifRevision = OptionalLong(parameters, "ifRevision");
                return ToElement(await _window.AutomationUndoRedoAsync(redo: true, ifRevision).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.SelectItems:
            {
                RejectUnknownParams(parameters, "items", "clear", "additive", "timelineId");
                JsonElement? items = TryProperty(parameters, "items", out var itemsEl) && itemsEl.ValueKind != JsonValueKind.Null
                    ? itemsEl.Clone() : null;
                bool clear = OptionalBool(parameters, "clear") ?? false;
                bool additive = OptionalBool(parameters, "additive") ?? false;
                string? timelineId = OptionalString(parameters, "timelineId");
                return ToElement(_window.AutomationSelect(items, clear, additive, timelineId));
            }
            case AutomationProtocol.Methods.SetPlayhead:
            {
                RejectUnknownParams(parameters, "frame");
                int frame = RequireInt(parameters, "frame", minimum: 0);
                return ToElement(_window.AutomationSetPlayhead(frame));
            }
            case AutomationProtocol.Methods.OpenGroup:
            {
                RejectUnknownParams(parameters, "groupId", "segmentId");
                string? groupId = OptionalString(parameters, "groupId");
                string? segmentId = OptionalString(parameters, "segmentId");
                if ((groupId == null) == (segmentId == null))
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "Provide exactly one of groupId or segmentId.");
                return ToElement(_window.AutomationOpenGroup(groupId, segmentId));
            }
            case AutomationProtocol.Methods.CloseGroup:
            {
                RejectUnknownParams(parameters, "all");
                bool all = OptionalBool(parameters, "all") ?? false;
                return ToElement(_window.AutomationCloseGroup(all));
            }
            case AutomationProtocol.Methods.ProjectNew:
            {
                RejectUnknownParams(parameters, "settings", "discardUnsaved", "matchFirstClip");
                JsonElement? settings = TryProperty(parameters, "settings", out var settingsEl) && settingsEl.ValueKind != JsonValueKind.Null
                    ? settingsEl.Clone() : null;
                bool discardUnsaved = OptionalBool(parameters, "discardUnsaved") ?? false;
                bool matchFirstClip = OptionalBool(parameters, "matchFirstClip") ?? false;
                return ToElement(await _window.AutomationProjectNewAsync(settings, discardUnsaved, matchFirstClip).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.ProjectOpen:
            {
                RejectUnknownParams(parameters, "path", "discardUnsaved");
                string path = RequireString(parameters, "path");
                bool discardUnsaved = OptionalBool(parameters, "discardUnsaved") ?? false;
                return ToElement(await _window.AutomationProjectOpenAsync(path, discardUnsaved).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.ProjectSave:
                RejectUnknownParams(parameters);
                return ToElement(_window.AutomationProjectSave());
            case AutomationProtocol.Methods.ProjectSaveAs:
            {
                RejectUnknownParams(parameters, "path", "overwrite");
                string path = RequireString(parameters, "path");
                bool overwrite = OptionalBool(parameters, "overwrite") ?? false;
                return ToElement(_window.AutomationProjectSaveAs(path, overwrite));
            }
            case AutomationProtocol.Methods.MediaImport:
            {
                RejectUnknownParams(parameters, "paths", "waitSeconds");
                if (!TryProperty(parameters, "paths", out var pathsEl) || pathsEl.ValueKind != JsonValueKind.Array)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "paths is required and must be an array of media file paths.");
                var paths = new List<string>();
                int index = 0;
                foreach (var item in pathsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                            $"paths[{index}] must be a string.");
                    paths.Add(item.GetString()!);
                    index++;
                }
                double waitSeconds = OptionalWaitSeconds(parameters, "waitSeconds", 15);
                return ToElement(await _window.AutomationMediaImportAsync(paths, waitSeconds, cancellationToken)
                    .ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.MediaRefresh:
            {
                RejectUnknownParams(parameters, "mediaId", "waitSeconds");
                string mediaId = RequireString(parameters, "mediaId");
                double waitSeconds = OptionalWaitSeconds(parameters, "waitSeconds", 15);
                return ToElement(await _window.AutomationMediaRefreshAsync(mediaId, waitSeconds, cancellationToken)
                    .ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.MediaRelink:
            {
                RejectUnknownParams(parameters, "mediaId", "path", "waitSeconds");
                string mediaId = RequireString(parameters, "mediaId");
                string path = RequireString(parameters, "path");
                double waitSeconds = OptionalWaitSeconds(parameters, "waitSeconds", 15);
                return ToElement(await _window.AutomationMediaRelinkAsync(mediaId, path, waitSeconds, cancellationToken)
                    .ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.MediaRemove:
            {
                RejectUnknownParams(parameters, "mediaId", "removeUses");
                string mediaId = RequireString(parameters, "mediaId");
                bool removeUses = OptionalBool(parameters, "removeUses") ?? false;
                return ToElement(_window.AutomationMediaRemove(mediaId, removeUses));
            }
            case AutomationProtocol.Methods.MediaSetAudioReplacement:
            {
                RejectUnknownParams(parameters, "mediaId", "replacementId");
                string mediaId = RequireString(parameters, "mediaId");
                if (!TryProperty(parameters, "replacementId", out var replacementEl))
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "replacementId is required (use null to clear the replacement).");
                string? replacementId;
                if (replacementEl.ValueKind == JsonValueKind.Null)
                    replacementId = null;
                else if (replacementEl.ValueKind == JsonValueKind.String)
                    replacementId = replacementEl.GetString();
                else
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "replacementId must be a string or null.");
                return ToElement(_window.AutomationMediaSetAudioReplacement(mediaId, replacementId));
            }
            case AutomationProtocol.Methods.JobStatus:
            {
                RejectUnknownParams(parameters, "jobId", "waitSeconds");
                string jobId = RequireString(parameters, "jobId");
                double waitSeconds = OptionalWaitSeconds(parameters, "waitSeconds", 0);
                return ToElement(await _window.AutomationJobStatusAsync(jobId, waitSeconds, cancellationToken)
                    .ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.JobCancel:
            {
                RejectUnknownParams(parameters, "jobId");
                string jobId = RequireString(parameters, "jobId");
                return ToElement(await _window.AutomationJobCancelAsync(jobId).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.ExportOptions:
                RejectUnknownParams(parameters);
                return ToElement(_window.AutomationExportOptions());
            case AutomationProtocol.Methods.ExportStart:
            {
                RejectUnknownParams(parameters, "settings", "base", "outputPath", "range", "snapshot", "overwrite", "waitSeconds");
                JsonElement? settings = null;
                if (TryProperty(parameters, "settings", out var settingsEl))
                {
                    if (settingsEl.ValueKind != JsonValueKind.Object)
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                            "settings must be an object.");
                    settings = settingsEl.Clone();
                }
                string baseMode = OptionalString(parameters, "base") ?? "defaults";
                string? outputPath = OptionalString(parameters, "outputPath");
                JsonElement? range = null;
                if (TryProperty(parameters, "range", out var rangeEl) && rangeEl.ValueKind != JsonValueKind.Null)
                {
                    if (rangeEl.ValueKind != JsonValueKind.Object)
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                            "range must be an object with start and end integers.");
                    range = rangeEl.Clone();
                }
                bool snapshot = OptionalBool(parameters, "snapshot") ?? true;
                bool overwrite = OptionalBool(parameters, "overwrite") ?? false;
                double waitSeconds = OptionalWaitSeconds(parameters, "waitSeconds", 0);
                return ToElement(await _window.AutomationExportStartAsync(settings, baseMode, outputPath,
                    range, snapshot, overwrite, waitSeconds, cancellationToken).ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.AnalyzeBeats:
            {
                RejectUnknownParams(parameters,
                    "mediaId", "timelineId", "itemId", "startFrame", "endFrame",
                    "minBpm", "maxBpm", "bpmHint", "beatsPerBar", "downbeatOffset", "downbeatsOnly",
                    "includeOnsets", "onsetBand", "minOnsetStrength", "includeSections",
                    "outputPath", "overwrite");
                string? mediaId = OptionalString(parameters, "mediaId");
                string? timelineId = OptionalString(parameters, "timelineId");
                string? itemId = OptionalString(parameters, "itemId");
                int? startFrame = OptionalNullableInt(parameters, "startFrame", minimum: 0);
                int? endFrame = OptionalNullableInt(parameters, "endFrame", minimum: 0);
                double minBpm = OptionalDouble(parameters, "minBpm", 60.0, minimum: 30.0, maximum: 290.0);
                double maxBpm = OptionalDouble(parameters, "maxBpm", 180.0, minimum: 31.0, maximum: 300.0);
                if (maxBpm <= minBpm)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        $"maxBpm ({maxBpm}) must be greater than minBpm ({minBpm}).");
                double? bpmHint = OptionalNullableDouble(parameters, "bpmHint", minimum: 30.0, maximum: 300.0);
                int beatsPerBar = OptionalInt(parameters, "beatsPerBar", 4, minimum: 1);
                if (beatsPerBar > 16)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "beatsPerBar must be between 1 and 16.");
                int? downbeatOffset = OptionalNullableInt(parameters, "downbeatOffset", minimum: 0);
                if (downbeatOffset is int dbo && dbo >= beatsPerBar)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        $"downbeatOffset ({dbo}) must be < beatsPerBar ({beatsPerBar}).");
                bool downbeatsOnly = OptionalBool(parameters, "downbeatsOnly") ?? false;
                bool includeOnsets = OptionalBool(parameters, "includeOnsets") ?? false;
                string? onsetBandStr = OptionalString(parameters, "onsetBand");
                OnsetBand onsetBand = (onsetBandStr?.Trim().ToLowerInvariant()) switch
                {
                    null or "all" => OnsetBand.All,
                    "low" => OnsetBand.Low,
                    "mid" => OnsetBand.Mid,
                    "high" => OnsetBand.High,
                    _ => throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        $"Unknown onsetBand '{onsetBandStr}'. Use all, low, mid or high."),
                };
                double minOnsetStrength = OptionalDouble(parameters, "minOnsetStrength", 0.30, minimum: 0.01, maximum: 1.0);
                bool includeSections = OptionalBool(parameters, "includeSections") ?? false;
                string? outputPath = OptionalString(parameters, "outputPath");
                bool overwrite = OptionalBool(parameters, "overwrite") ?? false;

                var options = new BeatAnalysisOptions
                {
                    MinBpm = minBpm,
                    MaxBpm = maxBpm,
                    BpmHint = bpmHint,
                    BeatsPerBar = beatsPerBar,
                    DownbeatOffset = downbeatOffset,
                    IncludeOnsets = includeOnsets,
                    OnsetBand = onsetBand,
                    MinOnsetStrength = minOnsetStrength,
                    IncludeSections = includeSections,
                };
                return ToElement(await _window.AutomationAnalyzeBeatsAsync(
                    mediaId, timelineId, itemId, startFrame, endFrame, options,
                    downbeatsOnly, outputPath, overwrite, cancellationToken)
                    .ConfigureAwait(true));
            }
            case AutomationProtocol.Methods.GetAudioEnvelope:
            {
                RejectUnknownParams(parameters,
                    "mediaId", "timelineId", "itemId", "startFrame", "endFrame",
                    "bucketFrames", "maxBuckets", "silenceThresholdDb", "minSilenceSeconds");
                string? mediaId = OptionalString(parameters, "mediaId");
                string? timelineId = OptionalString(parameters, "timelineId");
                string? itemId = OptionalString(parameters, "itemId");
                int? startFrame = OptionalNullableInt(parameters, "startFrame", minimum: 0);
                int? endFrame = OptionalNullableInt(parameters, "endFrame", minimum: 0);
                int? bucketFrames = OptionalNullableInt(parameters, "bucketFrames", minimum: 1);
                int maxBuckets = OptionalInt(parameters, "maxBuckets", 200, minimum: 1);
                if (maxBuckets > 1000)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        "maxBuckets must be between 1 and 1000.");
                double silenceThresholdDb = OptionalDouble(parameters, "silenceThresholdDb", -45.0, minimum: -96.0, maximum: 0.0);
                double minSilenceSeconds = OptionalDouble(parameters, "minSilenceSeconds", 0.25, minimum: 0.02, maximum: 600.0);

                var options = new EnvelopeOptions
                {
                    BucketFrames = bucketFrames,
                    MaxBuckets = maxBuckets,
                    SilenceThresholdDb = silenceThresholdDb,
                    MinSilenceSeconds = minSilenceSeconds,
                };
                return ToElement(await _window.AutomationGetAudioEnvelopeAsync(
                    mediaId, timelineId, itemId, startFrame, endFrame, options, cancellationToken)
                    .ConfigureAwait(true));
            }
            default:
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.UnknownMethod,
                    $"Unknown automation method '{method}'.", new { method });
        }
    }

    private static void RejectUnknownParams(JsonElement? parameters, params string[] allowed)
    {
        var p = ParamsObject(parameters);
        if (p is not { ValueKind: JsonValueKind.Object } obj) return;
        foreach (var property in obj.EnumerateObject())
        {
            if (allowed.Contains(property.Name, StringComparer.Ordinal)) continue;
            string message = allowed.Length == 0
                ? $"Unknown parameter '{property.Name}'. This method accepts no parameters."
                : $"Unknown parameter '{property.Name}'. Allowed parameters: {string.Join(", ", allowed)}.";
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, message);
        }
    }

    private static JsonElement ToElement(object value) =>
        JsonSerializer.SerializeToElement(value, AutomationProtocol.Json);

    private static JsonElement? ParamsObject(JsonElement? parameters)
    {
        if (parameters is not { } p || p.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return null;
        if (p.ValueKind != JsonValueKind.Object)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, "params must be a JSON object.");
        return p;
    }

    private static bool TryProperty(JsonElement? parameters, string name, out JsonElement value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out value))
            return true;
        value = default;
        return false;
    }

    private static string? OptionalString(JsonElement? parameters, string name)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be a string.");
        return v.GetString();
    }

    private static int OptionalInt(JsonElement? parameters, string name, int fallback, int minimum)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be an integer.");
        if (n < minimum)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be >= {minimum}.");
        return n;
    }

    private static bool? OptionalBool(JsonElement? parameters, string name)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be a boolean.");
        return v.GetBoolean();
    }

    private static string RequireString(JsonElement? parameters, string name)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"{name} is required and must be a string.");
        if (v.ValueKind != JsonValueKind.String)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be a string.");
        return v.GetString()!;
    }

    private static int RequireInt(JsonElement? parameters, string name, int minimum)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"{name} is required and must be an integer.");
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be an integer.");
        if (n < minimum)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be >= {minimum}.");
        return n;
    }

    private static long? OptionalLong(JsonElement? parameters, string name)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long n))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be an integer.");
        if (n < 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be >= 0.");
        return n;
    }

    private static double OptionalWaitSeconds(JsonElement? parameters, string name, double fallback)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double n) || !double.IsFinite(n))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"{name} must be a finite number of seconds.");
        if (n < 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be >= 0.");
        return n;
    }

    private static int? OptionalNullableInt(JsonElement? parameters, string name, int minimum)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be an integer.");
        if (n < minimum)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be >= {minimum}.");
        return n;
    }

    private static double OptionalDouble(JsonElement? parameters, string name, double fallback, double minimum, double maximum) =>
        OptionalNullableDouble(parameters, name, minimum, maximum) ?? fallback;

    private static double? OptionalNullableDouble(JsonElement? parameters, string name, double minimum, double maximum)
    {
        if (!TryProperty(parameters, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double n) || !double.IsFinite(n))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, $"{name} must be a finite number.");
        if (n < minimum || n > maximum)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"{name} must be between {minimum} and {maximum}.");
        return n;
    }
}
