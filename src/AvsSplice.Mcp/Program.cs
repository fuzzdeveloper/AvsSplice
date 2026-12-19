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
                "The app endpoint is opt-in (Options → Enable local AI automation endpoint, or launch with --automation). " +
                "Available tools cover inspection, presentation, live editing, project control, media and export: list_instances, select_instance, get_state, " +
                "get_project, describe_operations, validate_script, get_script, capture_frame, set_view, apply_operations, undo, redo, select_items, set_playhead, " +
                "open_group, close_group, project_new, project_open, project_save, project_save_as, media_import, media_refresh, media_relink, media_remove, " +
                "media_set_audio_replacement, job_status, job_cancel, export_options and export_start. " +
                "describe_operations returns the operation catalog/schema for apply_operations; it does not execute changes. " +
                "apply_operations edits main-track clips, groups (create/ungroup), overlays, text, audio, motion keyframes, custom code, project settings and timeline fades, and supports dryRun, atomic rollback and an ifRevision guard. " +
                "open_group and close_group navigate group timelines. media_import/media_refresh/media_relink are asynchronous job tools (default waitSeconds 15); media_remove/media_set_audio_replacement are synchronous. export_options lists export settings/tools/encoders; export_start starts an export job in the visible Export window (always the root project timeline) using the single-export gate (default waitSeconds 0); job_status/job_cancel manage all jobs. " +
                "Async job tools have two error channels: a call that creates a job normally returns ok:true even when the job later fails; inspect job.state (queued|running|completed|failed|cancelled); when failed inspect job.error.code. Envelope errors (ok:false) are argument/setup refusals such as invalidParams, itemNotFound, revisionMismatch, targetExists, scriptError, noFrames, invalidState (including export already running or active media job interrupted by project replacement), blockedByDialog. job_status(waitSeconds>0) waits for the next change, not completion, so loop until state is terminal. progress is 0..1 and step is opaque; job_cancel is best-effort and may return completed if the job raced to finish. " +
                "Instance resolution: per-call instanceId, then sticky select_instance, then the sole live instance (otherwise ambiguousInstance/noInstances). " +
                "Target timeline defaults: validate_script/get_script default to \"root\" (project timeline) and do not follow navigation; capture_frame, apply_operations and select_items default to the active timeline (get_state.currentTimeline). " +
                "Call mutating tools sequentially and wait for each result; parallel calls have no ordering guarantee. " +
                "Every tool result is a JSON envelope in structuredContent and text: success {ok:true,data}, error {ok:false,error:{code,message,details?}} with isError=true. " +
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
