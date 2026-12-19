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
                "Available tools provide read-only inspection plus presentation control: list_instances, select_instance, get_state, " +
                "get_project, describe_operations, validate, get_script, capture_frame and set_view. " +
                "Mutation, media and export tools are not available; describe_operations only returns reference catalog data and cannot execute changes. " +
                "Instance resolution: per-call instanceId, then sticky select_instance, then the sole live instance (otherwise ambiguousInstance/noInstances). " +
                "Target timeline defaults: validate/get_script default to \"root\" (project timeline); capture_frame defaults to the active timeline (get_state.currentTimeline). " +
                "Every tool result is a JSON envelope in structuredContent and text: success {ok:true,data}, error {ok:false,error:{code,message,details?}} with isError=true. " +
                "Error codes include invalidParams, invalidState, blockedByDialog, timelineNotFound, scriptError, noFrames, captureFailed, unavailable, internalError, noInstances, ambiguousInstance, instanceNotFound and unknownTool. " +
                "While an interactive modal dialog is open, set_view fails with blockedByDialog and is never dismissed automatically; read-only calls may still work. " +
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
