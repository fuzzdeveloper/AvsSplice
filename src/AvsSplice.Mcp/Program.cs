// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text;
using AvsSplice.Automation.Contracts;
using AvsSplice.Mcp;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

return await McpProgram.RunAsync(args).ConfigureAwait(false);

internal static class McpProgram
{
    public const string InstancesFolderEnv = "AVSSPLICE_AUTOMATION_INSTANCES";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        string? folder = Environment.GetEnvironmentVariable(InstancesFolderEnv);
        if (string.IsNullOrWhiteSpace(folder)) folder = null;
        var session = new BridgeSession(folder);
        var tools = AutomationTools.All();

        var options = new McpServerOptions
        {
            ServerInfo = new Implementation
            {
                Name = "avssplice",
                Title = "AvsSplice live control",
                Version = typeof(McpProgram).Assembly.GetName().Version?.ToString() ?? "0.0.0",
                Description = "Inspect and control a running AvsSplice editor over its local named-pipe automation endpoint.",
            },
            ServerInstructions =
                "AvsSplice is a Windows video editor. This bridge controls a live, visible editor instance. " +
                "The app endpoint is opt-in (Options → Enable MCP endpoint, or launch with --automation). " +
                "Available tools cover inspection, presentation, audio analysis, live editing, project control, media and export: list_instances, select_instance, get_state, " +
                "get_project, describe_operations, validate_script, get_script, capture_frame, set_view, apply_operations, undo, redo, select_items, set_playhead, " +
                "open_group, close_group, project_new, project_open, project_save, project_save_as, media_import, media_refresh, media_relink, media_remove, " +
                "media_set_audio_replacement, job_status, job_cancel, export_options, export_start, analyze_beats and get_audio_envelope. " +
                "analyze_beats detects BPM, beat/bar frames, optional downbeat-only projection, band-filtered onsets and energy sections for a media item, timeline mix or individual audio/main clip (mapped directly to project frames for beat-synced editing); it is almost always large (3 minutes of audio can reach ~50k tokens) so prefer downbeatsOnly=true or outputPath (writes the full result JSON to disk and returns a compact summary with resolved absolute path, byte size, keys and counts); get_audio_envelope returns bounded peak/RMS loudness buckets and silence intervals. " +
                "describe_operations returns the operation catalog/schema for apply_operations; it does not execute changes (use compact:true to list, or operation:\"<name>\" for one full schema without repeating shared conventions). " +
                "apply_operations edits main-track clips (including blocking main.split_by_scene ffmpeg scene-change splitting over a clip's trimmed range), groups (create/ungroup), overlays, text, audio, motion keyframes, custom code, project settings and timeline fades, and supports dryRun, atomic rollback and an ifRevision guard. " +
                "open_group and close_group navigate group timelines. media_import/media_refresh/media_relink are asynchronous job tools (default waitSeconds 15); media_remove/media_set_audio_replacement are synchronous. export_options lists export settings/tools/encoders; export_start starts an export job in the visible Export window (always the root project timeline) using the single-export gate (default waitSeconds 0); job_status/job_cancel manage all jobs. " +
                "Async job tools have two error channels: a call that creates a job normally returns ok:true even when the job later fails; ok:true is only envelope success and isError is not set for job failures, so always inspect job.state (queued|running|completed|failed|cancelled) and treat failed/cancelled as failure; when failed inspect job.error.code/message/details. Envelope errors (ok:false) are argument/setup refusals such as invalidParams, itemNotFound, revisionMismatch, targetExists, scriptError, noFrames, invalidState (including export already running or active media job interrupted by project replacement), blockedByDialog. job_status(waitSeconds>0) waits for the next change, not completion, so loop until state is terminal. progress is 0..1 and step is opaque; job_cancel is best-effort and may return completed if the job raced to finish. " +
                "Instance resolution: per-call instanceId, then sticky select_instance, then the sole live instance (otherwise ambiguousInstance/noInstances). " +
                "Target timeline defaults: validate_script/get_script default to \"root\" (project timeline) and do not follow navigation; capture_frame, apply_operations, select_items, analyze_beats and get_audio_envelope default to the active timeline (get_state.currentTimeline). " +
                "project.path is null while untitled (no .avsproj exists on disk yet) and non-null after open/save. Relative media/export/analyze_beats outputPath paths resolve against the saved project's folder when project.path is set; while untitled they resolve against the first media-bin item's folder if the bin is non-empty, otherwise the app process current directory—never the MCP client's working directory. The untitled base can change after the first import, so prefer absolute paths while untitled. " +
                "Media item frameCount and frames are project-frame lengths of the normalized source at settings.fps (ordinary video loads at project fps by timestamp), not the source file's native-fps frame count; durationSeconds/fps in probe info are source probe values. frameCount is exact when measured=true and frames equals it then; otherwise frames is estimated. " +
                "A project_new project has formatPending:false by default (media_import will not auto-match its format); pass matchFirstClip:true to enable the UI's Match the first clip pending-format mode so the first imported video sets project size/fps/audio. Alternatively call project.update_settings from the imported job item's probed info (same match-first-clip rule; pixel type unchanged) before adding clips. An audio clip's volume is its own gain; its mainVolume ducks/replaces the main track's audio while it plays, while main-track clip gain is main.add_media.volume. " +
                "Call mutating tools sequentially and wait for each result; parallel calls have no ordering guarantee. " +
                "Every tool result is a JSON envelope in structuredContent and text: success {ok:true,data}, error {ok:false,error:{code,message,details?}} with isError=true. For async job tools, ok:true plus isError=false only means the call returned a job object: still check data.state and data.error, because a failed media_import/media_refresh/media_relink/export_start call is ok:true with data.state=\"failed\" and data.error. " +
                "Error codes include invalidParams, invalidState, blockedByDialog, timelineNotFound, operationFailed, revisionMismatch, projectDirty, targetExists, fileNotFound, projectLoadFailed, itemNotFound, scriptError, noFrames, captureFailed, unavailable, internalError, noInstances, ambiguousInstance, instanceNotFound and unknownTool. " +
                "While an interactive modal dialog is open, editing, history, selection, playhead and project lifecycle calls fail with blockedByDialog (get_state.blockingDialog is { kind, title }) and are never dismissed automatically; read-only calls may still work. Non-modal windows such as Export are not blocking dialogs. " +
                "Ids are monotonic within the app process and are not recycled after removal or project_new; re-read state instead of assuming old ids. " +
                "Never try to drive the editor through UI Automation or pixels.",
            Capabilities = new ServerCapabilities
            {
                Tools = new ToolsCapability { ListChanged = false },
            },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = tools }),
                CallToolHandler = (context, ct) =>
                {
                    var parms = context.Params;
                    if (parms == null)
                        return ValueTask.FromResult(new CallToolResult
                        {
                            IsError = true,
                            Content = [new TextContentBlock { Text = "Missing tool call parameters." }],
                        });
                    return new ValueTask<CallToolResult>(session.CallToolAsync(parms.Name, parms.Arguments, ct));
                },
            },
        };

        await using var server = McpServer.Create(new StdioServerTransport(options), options);
        await server.RunAsync(cancellationToken).ConfigureAwait(false);
        return 0;
    }
}
