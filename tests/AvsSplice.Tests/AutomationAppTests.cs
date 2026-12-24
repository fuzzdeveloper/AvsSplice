// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Dialogs;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core;
using AvsSplice.Core.Export;
using AvsSplice.Core.Model;
using AvsSplice.Mcp;
using ModelContextProtocol.Protocol;

namespace AvsSplice.Tests;

/// <summary>
/// End-to-end automation tests against a real MainWindow and named-pipe endpoint on an STA
/// dispatcher. No mouse gestures and no shown window; captures use AviSynth's host.
/// </summary>
public sealed class AutomationAppTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("avssplice-auto-app-");

    public void Dispose()
    {
        try { _dir.Delete(true); } catch { /* temp session files may linger briefly */ }
    }

    private static object? Field(MainWindow w, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);

    private static void SetField(MainWindow w, string name, object? value) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, value);

    private static TimelineView TimelineOf(MainWindow w) => (TimelineView)w.FindName("Timeline");

    private static AppSettings SettingsOf(MainWindow w) => (AppSettings)Field(w, "_settings")!;

    private static void UseProject(MainWindow w, Project project, string? path)
    {
        SetField(w, "_project", project);
        SetField(w, "_projectPath", path);
        SetField(w, "_dirty", false);
        SetField(w, "_mode", PreviewMode.Timeline);
        TimelineOf(w).Project = project;
        w.TouchProject();
        w.TouchView();
    }

    private static void Cleanup(MainWindow window)
    {
        try { window.StopAutomationServer(); } catch { /* ignore */ }
        ((DispatcherTimer)Field(window, "_autosaveTimer")!).Stop();
        ((PreviewPanel)window.FindName("Preview")).Shutdown();
        ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!).Dispose();
    }

    private static Project SampleProject()
    {
        var p = new Project
        {
            Settings = new ProjectSettings
            {
                Width = 320,
                Height = 180,
                Fps = Rational.Fps30,
                PixelType = PixelType.YV12,
                SourceLoader = SourceLoader.FFMS2,
            },
        };
        p.Timeline.Main.Add(new Segment { Id = "s1", BlankColor = 0x102030, In = 0, Out = 29 });
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", Kind = OverlayKind.Box, Start = 5, Length = 10, Width = 50, Height = 20,
            BoxColor = 0x445566, Label = "box",
        });
        p.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "Title", Start = 1, Length = 8 });
        var group = new Group { Id = "g1" };
        group.Content.Main.Add(new Segment { Id = "s2", BlankColor = 0x000000, In = 0, Out = 9 });
        group.Content.Texts.Add(new TextItem { Id = "t2", Text = "Inner", Start = 2, Length = 4 });
        p.Groups.Add(group);
        p.Timeline.Main.Add(new Segment { Id = "s3", GroupId = "g1", Label = "Scene", In = 0, Out = 9 });
        return p;
    }

    private static async Task AssertHandshakeError(AutomationDiscoveryInfo info, int version, string token, string code)
    {
        using var pipe = new NamedPipeClientStream(".", info.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.ConnectAsync(2000, cts.Token);
        var request = new AutomationRequest
        {
            Id = "hello",
            Method = AutomationProtocol.Methods.Hello,
            Params = JsonSerializer.SerializeToElement(new HelloParams
            {
                ProtocolVersion = version,
                Token = token,
                ClientName = "test",
            }, AutomationProtocol.Json),
        };
        await AutomationFraming.WriteMessageAsync(pipe, request, cts.Token);
        using var doc = await AutomationFraming.ReadMessageAsync(pipe, cts.Token);
        Assert.NotNull(doc);
        var response = doc!.RootElement.Deserialize<AutomationResponse>(AutomationProtocol.Json)!;
        Assert.False(response.Ok);
        Assert.Equal(code, response.Error!.Code);
    }

    [Fact]
    public void AutomationIndicatorShowsActiveAndLingersAfterClientDisconnect() => OnStaAsync(async () =>
    {
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            Assert.True(window.StartAutomationServer(folder));
            var status = (TextBlock)window.FindName("AutomationStatus");
            Assert.Equal("MCP: listening", status.Text);

            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            var client = await AutomationClient.ConnectAsync(info);
            for (int i = 0; i < 200 && status.Text != "MCP: active"; i++) await Task.Delay(10);
            Assert.Equal("MCP: active", status.Text);

            client.Dispose();
            var server = Field(window, "_automationServer")!;
            for (int i = 0; i < 200 && (int)server.GetType().GetProperty("ClientCount")!.GetValue(server)! > 0; i++)
                await Task.Delay(10);
            var update = typeof(MainWindow).GetMethod("UpdateAutomationIndicator",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            update.Invoke(window, null);
            Assert.Equal("MCP: active", status.Text);

            server.GetType().GetField("_lastClientActivityTick",
                BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(server, Environment.TickCount64 - 6000);
            update.Invoke(window, null);
            Assert.Equal("MCP: listening", status.Text);
        }
        finally { Cleanup(window); }
    });

    [Fact]
    public void ReadOnlySurfaceWorksOverNamedPipe() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            string projectPath = Path.Combine(_dir.FullName, "sample.avsproj");
            UseProject(window, SampleProject(), projectPath);

            Assert.True(window.StartAutomationServer(folder));
            var status = (TextBlock)window.FindName("AutomationStatus");
            Assert.Equal(Visibility.Visible, status.Visibility);
            Assert.Contains("listening", status.Text);

            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            Assert.Equal(projectPath, info.ProjectPath);
            Assert.Equal("sample", info.ProjectTitle);
            Assert.False(string.IsNullOrEmpty(info.Token));

            await AssertHandshakeError(info, 999, info.Token, AutomationProtocol.ErrorCodes.IncompatibleProtocol);
            await AssertHandshakeError(info, AutomationProtocol.Version, "not-the-token", AutomationProtocol.ErrorCodes.HandshakeFailed);

            using var client = await AutomationClient.ConnectAsync(info);
            Assert.Equal("sample", client.Hello.ProjectTitle);
            Assert.Equal(projectPath, client.Hello.ProjectPath);

            var stateResponse = await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new
            {
                include = new[]
                {
                    "revisions", "project", "settings", "media", "timelines", "currentTimeline",
                    "groupPath", "selection", "playhead", "view", "undo", "problems", "jobs", "blockingDialog",
                },
            });
            Assert.True(stateResponse.Ok, stateResponse.Error?.Message);
            var state = JsonSerializer.Deserialize<GetStateResult>(
                stateResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(projectPath, state.Project.Path);
            Assert.Equal("sample", state.Project.Title);
            Assert.False(state.Project.Dirty);
            Assert.False(state.Project.FormatPending);
            Assert.Equal(320, state.Settings.Width);
            Assert.Equal(180, state.Settings.Height);
            Assert.Equal(30, state.Settings.Fps.Num);
            Assert.Equal("yV12", state.Settings.PixelType);
            Assert.Equal("ffmS2", state.Settings.SourceLoader);
            Assert.Equal("#000000", state.Settings.BorderColor);
            Assert.Equal(0, state.Media.Count);
            Assert.Equal(2, state.Timelines.Count);
            var root = state.Timelines.Single(t => t.Id == "root");
            Assert.Null(root.GroupId);
            Assert.Equal(40, root.Length);
            Assert.Equal(40.0 / 30.0, root.DurationSeconds, 6);
            Assert.Equal(2, root.Main.Count);
            Assert.Equal(("s1", 0, 29, 30, 0x102030), SegmentTuple(root.Main[0]));
            Assert.Equal("#102030", root.Main[0].BlankColor);
            Assert.Equal(("s3", 30, 39, 10, (string?)"g1"), SegmentGroupTuple(root.Main[1]));
            Assert.Equal("Scene", root.Main[1].Label);
            var overlay = Assert.Single(root.Overlays);
            Assert.Equal(("o1", 5, 14, 10), (overlay.Id, overlay.Start, overlay.End, overlay.Length));
            Assert.Equal("box", overlay.Label);
            Assert.Equal("#445566", overlay.BoxColor);
            var text = Assert.Single(root.Texts);
            Assert.Equal(("t1", "Title", 1, 8), (text.Id, text.Text, text.Start, text.Length));
            var group = state.Timelines.Single(t => t.Id == "g1");
            Assert.Equal("g1", group.GroupId);
            Assert.Equal("Scene", group.Label);
            Assert.Equal(["g1"], group.Path);
            Assert.Equal(10, group.Length);
            Assert.Equal(("s2", 0, 9, 10, (string?)null), SegmentGroupTuple(Assert.Single(group.Main)));
            Assert.Equal("t2", Assert.Single(group.Texts).Id);
            Assert.Equal("root", state.CurrentTimeline);
            Assert.Empty(state.GroupPath);
            Assert.Equal("root", state.Playhead.TimelineId);
            Assert.Equal(40, state.Playhead.TimelineLength);
            Assert.Equal("none", state.Selection.Kind);
            Assert.Equal(-1, state.Selection.Index);
            Assert.Equal("timeline", state.View.PreviewMode);
            Assert.False(state.View.SimpleMode);
            Assert.False(state.Undo.CanUndo);
            Assert.False(state.Undo.CanRedo);
            Assert.Null(state.BlockingDialog);
            Assert.Empty(state.Jobs);
            Assert.Equal(0, state.Problems.ErrorCount);
            Assert.Equal(0, state.Problems.WarningCount);
            // Always included revisions, and the only-include filter.
            Assert.True(state.Revisions.ProjectRevision > 0);
            var limited = await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "view" } });
            var limitedJson = limited.Data!.Value;
            Assert.True(limitedJson.TryGetProperty("revisions", out _));
            Assert.True(limitedJson.TryGetProperty("view", out _));
            Assert.False(limitedJson.TryGetProperty("timelines", out _));
            var badInclude = await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "nope" } });
            Assert.False(badInclude.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badInclude.Error!.Code);
            var aliasInclude = await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "dialog" } });
            Assert.False(aliasInclude.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, aliasInclude.Error!.Code);
            var emptyInclude = await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = Array.Empty<string>() });
            Assert.True(emptyInclude.Ok);
            Assert.True(emptyInclude.Data!.Value.TryGetProperty("timelines", out _));
            Assert.True(emptyInclude.Data!.Value.TryGetProperty("view", out _));

            var projectResponse = await client.SendRequestAsync(AutomationProtocol.Methods.GetProject);
            Assert.True(projectResponse.Ok);
            var projectJson = projectResponse.Data!.Value;
            Assert.Equal(320, projectJson.GetProperty("settings").GetProperty("width").GetInt32());
            Assert.Equal("s1", projectJson.GetProperty("timeline").GetProperty("main")[0].GetProperty("id").GetString());
            Assert.Equal("g1", projectJson.GetProperty("groups")[0].GetProperty("id").GetString());

            var catalogResponse = await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations, new { category = "text" });
            Assert.True(catalogResponse.Ok);
            var catalog = JsonSerializer.Deserialize<OperationCatalogResult>(
                catalogResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.NotEmpty(catalog.Operations);
            Assert.All(catalog.Operations, o => Assert.Equal("text", o.Category));
            Assert.Contains(catalog.Operations, o => o.Name == "text.add");
            Assert.True(catalog.Common.ContainsKey("envelope"));
            var catalogOneResponse = await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations,
                new { category = "main", operation = "main.add_media" });
            Assert.True(catalogOneResponse.Ok);
            var catalogOne = JsonSerializer.Deserialize<OperationCatalogResult>(
                catalogOneResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("main.add_media", Assert.Single(catalogOne.Operations).Name);
            Assert.Empty(catalogOne.Common);
            Assert.False(catalogOneResponse.Data!.Value.TryGetProperty("common", out _));
            var catalogOneWithCommon = JsonSerializer.Deserialize<OperationCatalogResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations,
                    new { operation = "main.add_media", includeCommon = true })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.True(catalogOneWithCommon.Common.ContainsKey("envelope"));
            var noCommonResponse = await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations,
                new { operation = "overlay.add_media" });
            Assert.True(noCommonResponse.Ok);
            var noCommonJson = noCommonResponse.Data!.Value;
            Assert.False(noCommonJson.TryGetProperty("common", out _));
            var noCommon = JsonSerializer.Deserialize<OperationCatalogResult>(
                noCommonJson.GetRawText(), AutomationProtocol.Json)!;
            var noCommonOp = Assert.Single(noCommon.Operations);
            Assert.Equal("overlay.add_media", noCommonOp.Name);
            Assert.NotEmpty(noCommonOp.Fields);
            Assert.Contains(noCommonOp.Fields, f => f.Name == "width");
            var compactCatalog = JsonSerializer.Deserialize<OperationCatalogResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations,
                    new { category = "text", compact = true })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.True(compactCatalog.Compact);
            Assert.Empty(compactCatalog.Common);
            Assert.All(compactCatalog.Operations, o => Assert.Empty(o.Fields));
            var badOperation = await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations,
                new { operation = "main.no_such_operation" });
            Assert.False(badOperation.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badOperation.Error!.Code);

            var validateRootResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ValidateScript);
            Assert.True(validateRootResponse.Ok, validateRootResponse.Error?.Message);
            var validateRoot = JsonSerializer.Deserialize<ValidateResult>(
                validateRootResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(validateRoot.Valid);
            Assert.Equal(40, validateRoot.FrameCount);
            Assert.Equal("project", validateRoot.Scope);
            Assert.Equal("root", validateRoot.TimelineId);
            Assert.Empty(validateRoot.Problems.Errors);
            var validateExplicitRoot = await client.SendRequestAsync(AutomationProtocol.Methods.ValidateScript, new { timelineId = "root" });
            var validateExplicitRootResult = JsonSerializer.Deserialize<ValidateResult>(
                validateExplicitRoot.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("project", validateExplicitRootResult.Scope);
            Assert.Equal("root", validateExplicitRootResult.TimelineId);

            var validateGroupResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ValidateScript, new { timelineId = "g1" });
            var validateGroup = JsonSerializer.Deserialize<ValidateResult>(
                validateGroupResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(validateGroup.Valid);
            Assert.Equal(10, validateGroup.FrameCount);
            Assert.Equal("timeline", validateGroup.Scope);
            Assert.Equal("g1", validateGroup.TimelineId);
            var validateMissing = await client.SendRequestAsync(AutomationProtocol.Methods.ValidateScript, new { timelineId = "nope" });
            Assert.False(validateMissing.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.TimelineNotFound, validateMissing.Error!.Code);
            var rejectedScope = await client.SendRequestAsync(AutomationProtocol.Methods.ValidateScript, new { scope = "g1" });
            Assert.False(rejectedScope.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, rejectedScope.Error!.Code);
            Assert.Contains("Unknown parameter 'scope'", rejectedScope.Error.Message);
            var rejectedUnknown = await client.SendRequestAsync(AutomationProtocol.Methods.GetProject, new { bogus = 1 });
            Assert.False(rejectedUnknown.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, rejectedUnknown.Error!.Code);
            Assert.Contains("Unknown parameter 'bogus'", rejectedUnknown.Error.Message);
            var rejectedSetViewParam = await client.SendRequestAsync(AutomationProtocol.Methods.SetView,
                new { tab = "preview", bogus = 1 });
            Assert.False(rejectedSetViewParam.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, rejectedSetViewParam.Error!.Code);

            var scriptResponse = await client.SendRequestAsync(AutomationProtocol.Methods.GetScript, new { timelineId = "root", offset = 2, limit = 4 });
            Assert.True(scriptResponse.Ok, scriptResponse.Error?.Message);
            var script = JsonSerializer.Deserialize<GetScriptResult>(
                scriptResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("project", script.Scope);
            Assert.Equal("root", script.TimelineId);
            Assert.Equal(2, script.Offset);
            Assert.Equal(4, script.Limit);
            Assert.Equal(4, script.Text.Split('\n').Length);
            Assert.Equal(40, script.FrameCount);
            Assert.True(script.TotalLines > 4);
            Assert.True(script.Truncated);
            Assert.Empty(script.Problems.Errors);
            var eofScript = JsonSerializer.Deserialize<GetScriptResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.GetScript,
                    new { offset = script.TotalLines + 50, limit = 10 })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(script.TotalLines, eofScript.Offset);
            Assert.Equal(10, eofScript.Limit);
            Assert.Equal("", eofScript.Text);
            Assert.False(eofScript.Truncated);

            var groupScriptResponse = await client.SendRequestAsync(AutomationProtocol.Methods.GetScript, new { timelineId = "g1" });
            var groupScript = JsonSerializer.Deserialize<GetScriptResult>(
                groupScriptResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("timeline", groupScript.Scope);
            Assert.Equal("g1", groupScript.TimelineId);
            Assert.Equal(10, groupScript.FrameCount);
            Assert.False(string.IsNullOrWhiteSpace(groupScript.Text));
            var rejectedScriptScope = await client.SendRequestAsync(AutomationProtocol.Methods.GetScript, new { scope = "g1" });
            Assert.False(rejectedScriptScope.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, rejectedScriptScope.Error!.Code);

            // Structured script errors carry timeline/item ids.
            var problemProject = SampleProject();
            problemProject.Timeline.Audio.Add(new AudioClip
            {
                Id = "aMissing", MediaId = "missing-media", Start = 0, In = 0, Out = 4,
            });
            var setProjectField = typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!;
            setProjectField.SetValue(window, problemProject);
            TimelineOf(window).Project = problemProject;
            var badValidate = await client.SendRequestAsync(AutomationProtocol.Methods.ValidateScript);
            var badResult = JsonSerializer.Deserialize<ValidateResult>(
                badValidate.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.False(badResult.Valid);
            var problem = Assert.Single(badResult.Problems.Errors, e => e.Kind == "audio");
            Assert.Equal("root", problem.TimelineId);
            Assert.Equal("aMissing", problem.ItemId);
            Assert.True(badValidate.Ok);

            // Restore the valid sample project for view and capture checks.
            UseProject(window, SampleProject(), projectPath);
            TimelineOf(window).Playhead = 12;
            var beforeView = (await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "revisions", "playhead" } })).Data!.Value;
            long viewRev = beforeView.GetProperty("revisions").GetProperty("viewRevision").GetInt64();
            long projectRev = beforeView.GetProperty("revisions").GetProperty("projectRevision").GetInt64();
            int playhead = beforeView.GetProperty("playhead").GetProperty("frame").GetInt32();
            Assert.Equal(12, playhead);

            var captureResponse = await client.SendRequestAsync(AutomationProtocol.Methods.CaptureFrame,
                new { frame = 3, maxWidth = 160 });
            Assert.True(captureResponse.Ok, captureResponse.Error?.Message);
            var capture = JsonSerializer.Deserialize<CaptureFrameResult>(
                captureResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            try
            {
                Assert.True(File.Exists(capture.Path));
                Assert.Equal(160, capture.Width);
                Assert.Equal(90, capture.Height);
                Assert.Equal(320, capture.SourceWidth);
                Assert.Equal(180, capture.SourceHeight);
                Assert.Equal(3, capture.Frame);
                Assert.Equal("root", capture.TimelineId);
                Assert.False(capture.FromPresentedPreview);
                Assert.Equal(capture.Revisions.ProjectRevision, projectRev);
                Assert.Equal(capture.Revisions.ViewRevision, viewRev);
                byte[] png = File.ReadAllBytes(capture.Path);
                Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
                Assert.Equal(160, ReadPngInt(png, 16));
                Assert.Equal(90, ReadPngInt(png, 20));
            }
            finally
            {
                try { File.Delete(capture.Path); } catch { /* ignore */ }
            }

            var groupCaptureResponse = await client.SendRequestAsync(AutomationProtocol.Methods.CaptureFrame,
                new { frame = 5, timelineId = "g1", maxWidth = 0 });
            Assert.True(groupCaptureResponse.Ok, groupCaptureResponse.Error?.Message);
            var groupCapture = JsonSerializer.Deserialize<CaptureFrameResult>(
                groupCaptureResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            try
            {
                Assert.True(File.Exists(groupCapture.Path));
                Assert.Equal(320, groupCapture.Width);
                Assert.Equal(180, groupCapture.Height);
                Assert.Equal(5, groupCapture.Frame);
                Assert.Equal("g1", groupCapture.TimelineId);
                Assert.False(groupCapture.FromPresentedPreview);
            }
            finally
            {
                try { File.Delete(groupCapture.Path); } catch { /* ignore */ }
            }

            var groupDefaultCaptureResponse = await client.SendRequestAsync(AutomationProtocol.Methods.CaptureFrame,
                new { timelineId = "g1", maxWidth = 0 });
            Assert.True(groupDefaultCaptureResponse.Ok, groupDefaultCaptureResponse.Error?.Message);
            var groupDefaultCapture = JsonSerializer.Deserialize<CaptureFrameResult>(
                groupDefaultCaptureResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            try
            {
                Assert.Equal(0, groupDefaultCapture.Frame);
                Assert.Equal("g1", groupDefaultCapture.TimelineId);
                Assert.False(groupDefaultCapture.FromPresentedPreview);
            }
            finally
            {
                try { File.Delete(groupDefaultCapture.Path); } catch { /* ignore */ }
            }

            var outOfRangeCapture = await client.SendRequestAsync(AutomationProtocol.Methods.CaptureFrame,
                new { frame = 999, timelineId = "g1", maxWidth = 0 });
            Assert.False(outOfRangeCapture.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, outOfRangeCapture.Error!.Code);
            Assert.Equal(10, outOfRangeCapture.Error!.Details!.Value.GetProperty("frameCount").GetInt32());

            var missingCapture = await client.SendRequestAsync(AutomationProtocol.Methods.CaptureFrame,
                new { frame = 0, timelineId = "nope" });
            Assert.False(missingCapture.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.TimelineNotFound, missingCapture.Error!.Code);

            // Capture is read-only: playhead and revisions are unchanged.
            var afterCapture = (await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "revisions", "playhead" } })).Data!.Value;
            Assert.Equal(12, afterCapture.GetProperty("playhead").GetProperty("frame").GetInt32());
            Assert.Equal(viewRev, afterCapture.GetProperty("revisions").GetProperty("viewRevision").GetInt64());
            Assert.Equal(projectRev, afterCapture.GetProperty("revisions").GetProperty("projectRevision").GetInt64());

            // View control and revisions.
            var viewResponse = await client.SendRequestAsync(AutomationProtocol.Methods.SetView, new { tab = "script" });
            Assert.True(viewResponse.Ok, viewResponse.Error?.Message);
            var viewResult = JsonSerializer.Deserialize<SetViewResult>(
                viewResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("script", viewResult.Tab);
            Assert.False(viewResult.SimpleMode);
            Assert.True(viewResult.Revisions.ViewRevision > viewRev);

            var invalidView = await client.SendRequestAsync(AutomationProtocol.Methods.SetView,
                new { tab = "script", simpleMode = true });
            Assert.False(invalidView.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidState, invalidView.Error!.Code);
            var stillScript = (await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "view" } })).Data!.Value;
            Assert.Equal("script", stillScript.GetProperty("view").GetProperty("tab").GetString());
            Assert.False(stillScript.GetProperty("view").GetProperty("simpleMode").GetBoolean());

            var previewResponse = await client.SendRequestAsync(AutomationProtocol.Methods.SetView, new { tab = "preview" });
            Assert.True(previewResponse.Ok);
            var simpleResponse = await client.SendRequestAsync(AutomationProtocol.Methods.SetView, new { simpleMode = true });
            Assert.True(simpleResponse.Ok);
            var simpleState = (await client.SendRequestAsync(AutomationProtocol.Methods.GetState, new { include = new[] { "view" } })).Data!.Value;
            Assert.True(simpleState.GetProperty("view").GetProperty("simpleMode").GetBoolean());
            Assert.Equal("preview", simpleState.GetProperty("view").GetProperty("tab").GetString());
            var restoreSimple = await client.SendRequestAsync(AutomationProtocol.Methods.SetView, new { simpleMode = false });
            Assert.True(restoreSimple.Ok);

            var unknownMethod = await client.SendRequestAsync("no_such_method", new { });
            Assert.False(unknownMethod.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.UnknownMethod, unknownMethod.Error!.Code);

            window.StopAutomationServer();
            Assert.Empty(AutomationDiscoveryStore.ReadAll(folder));
            Assert.Equal(Visibility.Collapsed, status.Visibility);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void MediaJobsImportRefreshRelinkRemoveAndAudioReplacement() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-media");
        string projectPath = Path.Combine(_dir.FullName, "media.avsproj");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            var project = SampleProject();
            project.Media.Add(new MediaItem
            {
                Id = "aud1", Path = Path.Combine(_dir.FullName, "external-audio.wav"), Kind = MediaKind.Audio,
                Info = new MediaInfo { HasAudio = true, AudioRate = 48000, AudioChannels = 1, DurationSeconds = 1 },
            });
            project.Media.Add(new MediaItem
            {
                Id = "img1", Path = Path.Combine(_dir.FullName, "external-image.png"), Kind = MediaKind.Image,
            });
            UseProject(window, project, projectPath);
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);
            var bridge = new BridgeSession(folder);

            string aPath = WriteAvsScript("a.avs", 12, audio: true);
            string bPath = WriteAvsScript("b.avs", 6, audio: false);
            string cPath = WriteAvsScript("c.avs", 18, audio: false);
            string dPath = WriteAvsScript("d.avs", 8, audio: false);

            async Task<ApplyOperationsResult> Apply(params Dictionary<string, object?>[] ops)
            {
                var response = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations,
                    new { operations = ops });
                Assert.True(response.Ok, response.Error?.Message + " " + response.Error?.Details);
                return JsonSerializer.Deserialize<ApplyOperationsResult>(response.Data!.Value.GetRawText(),
                    AutomationProtocol.Json)!;
            }

            async Task<JobState> WaitJob(string method, object parameters)
            {
                var response = await client.SendRequestAsync(method, parameters);
                Assert.True(response.Ok, response.Error?.Message + " " + response.Error?.Details);
                return JsonSerializer.Deserialize<JobState>(response.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            }

            // Import two scripts in one job; the result embeds measured frame counts.
            var importResponse = await client.SendRequestAsync(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { "a.avs", "b.avs" }, waitSeconds = 30 });
            Assert.True(importResponse.Ok, importResponse.Error?.Message + " " + importResponse.Error?.Details);
            var importJob = JsonSerializer.Deserialize<JobState>(importResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("mediaImport", importJob.Kind);
            Assert.Equal("completed", importJob.State);
            Assert.Null(importJob.Error);
            var imported = importJob.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!;
            Assert.Equal(2, imported.MediaIds.Count);
            Assert.Equal(2, imported.Items.Count);
            var m1 = imported.Items.Single(i => i.FileName == "a.avs");
            var m2 = imported.Items.Single(i => i.FileName == "b.avs");
            Assert.Equal((12, 12, true, "video"), (m1.FrameCount, m1.Frames, m1.Measured, m1.Kind));
            Assert.True(m1.Info!.HasVideo);
            Assert.True(m1.Info.HasAudio);
            Assert.Equal((6, 6, true), (m2.FrameCount, m2.Frames, m2.Measured));
            Assert.False(m2.Info!.HasAudio);
            Assert.Null(m1.Status);
            Assert.False(m1.StatusIsError);

            var state = await StateAsync(client);
            Assert.True(state.Project.Dirty);
            Assert.Contains(state.Media.Items, m => m.Id == m1.MediaId && m.Path == aPath);
            var m2State = state.Media.Items.Single(m => m.Id == m2.MediaId);
            Assert.False(m2State.HasAudio);
            Assert.Null(m2State.AudioRate);
            Assert.Null(m2State.AudioChannels);
            Assert.True(state.Media.Items.Single(m => m.Id == m1.MediaId).IsScript);
            Assert.True(state.Media.Items.Single(m => m.Id == m1.MediaId).Exists);
            Assert.Equal("Import media", state.Undo.UndoLabel);
            var completedStatus = await client.SendRequestAsync(AutomationProtocol.Methods.JobStatus,
                new { jobId = importJob.JobId, waitSeconds = 0 });
            Assert.True(completedStatus.Ok);
            Assert.Equal("completed", completedStatus.Data!.Value.GetProperty("state").GetString());
            var cancelTerminal = await client.SendRequestAsync(AutomationProtocol.Methods.JobCancel,
                new { jobId = importJob.JobId });
            Assert.True(cancelTerminal.Ok);
            Assert.Equal("completed", cancelTerminal.Data!.Value.GetProperty("state").GetString());
            var unknownJob = await client.SendRequestAsync(AutomationProtocol.Methods.JobStatus, new { jobId = "j999" });
            Assert.False(unknownJob.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ItemNotFound, unknownJob.Error!.Code);
            var unknownCancel = await client.SendRequestAsync(AutomationProtocol.Methods.JobCancel, new { jobId = "j999" });
            Assert.False(unknownCancel.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ItemNotFound, unknownCancel.Error!.Code);

            // Partial import warns about missing files; importing only missing files fails the job.
            var partial = await WaitJob(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { "missing.avs", "a.avs" }, waitSeconds = 30 });
            Assert.Equal("completed", partial.State);
            var partialResult = partial.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!;
            Assert.Single(partialResult.MediaIds);
            Assert.Equal(m1.MediaId, partialResult.MediaIds[0]);
            Assert.Contains(partialResult.Warnings, w => w.Contains("missing.avs"));
            var failedImport = await WaitJob(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { "missing.avs" }, waitSeconds = 30 });
            Assert.Equal("failed", failedImport.State);
            Assert.Equal(1, failedImport.Progress);
            Assert.Equal("Failed", failedImport.Step);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, failedImport.Error!.Code);
            Assert.Contains("warnings", failedImport.Error.Details!.Value.GetRawText());

            // Add a main and an overlay use of m2 so refresh clamping and remove uses are exercised.
            var added = await Apply(
                Op("main.add_media", ("as", "clip"), ("mediaId", m2.MediaId), ("in", 0), ("out", 5)),
                Op("overlay.add_media", ("as", "ov"), ("mediaId", m2.MediaId), ("start", 1), ("length", 4)));
            string clipId = added.Operations[0].SegmentId!;
            string overlayId = added.Operations[1].OverlayId!;

            // Refresh picks up the new script length and clamps the existing main segment.
            long beforeRefresh = (await StateAsync(client)).Revisions.ProjectRevision;
            WriteAvsScript("b.avs", 4, audio: false);
            var refresh1 = await WaitJob(AutomationProtocol.Methods.MediaRefresh,
                new { mediaId = m2.MediaId, waitSeconds = 30 });
            Assert.Equal("completed", refresh1.State);
            var refresh1Result = refresh1.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!;
            Assert.Equal(4, refresh1Result.Items.Single().FrameCount);
            Assert.Equal(4, refresh1Result.Items.Single().Frames);
            Assert.Contains(refresh1Result.Warnings, w => w.Contains(clipId) && w.Contains("clamped"));
            Assert.NotNull(refresh1.Warnings);
            Assert.Equal(refresh1Result.Warnings, refresh1.Warnings);
            state = await StateAsync(client);
            Assert.True(state.Revisions.ProjectRevision > beforeRefresh);
            var refreshedClip = state.Timelines.Single(t => t.Id == "root").Main.Single(s => s.Id == clipId);
            Assert.Equal((0, 3, 4), (refreshedClip.In, refreshedClip.Out, refreshedClip.Length));
            Assert.Equal("Refresh media", state.Undo.UndoLabel);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Undo)).Ok);
            state = await StateAsync(client);
            Assert.Equal(6, state.Media.Items.Single(m => m.Id == m2.MediaId).FrameCount);
            Assert.Equal(6, state.Timelines.Single(t => t.Id == "root").Main.Single(s => s.Id == clipId).Length);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Redo)).Ok);
            state = await StateAsync(client);
            Assert.Equal(4, state.Media.Items.Single(m => m.Id == m2.MediaId).FrameCount);
            var redoneClip = state.Timelines.Single(t => t.Id == "root").Main.Single(s => s.Id == clipId);
            Assert.Equal((0, 3, 4), (redoneClip.In, redoneClip.Out, redoneClip.Length));

            WriteAvsScript("b.avs", 8, audio: false);
            var refresh2 = await WaitJob(AutomationProtocol.Methods.MediaRefresh,
                new { mediaId = m2.MediaId, waitSeconds = 30 });
            Assert.Equal("completed", refresh2.State);
            Assert.Equal(8, refresh2.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!.Items.Single().FrameCount);
            Assert.Equal(4, (await StateAsync(client)).Timelines.Single(t => t.Id == "root").Main.Single(s => s.Id == clipId).Length);

            File.Delete(bPath);
            var missingRefresh = await WaitJob(AutomationProtocol.Methods.MediaRefresh,
                new { mediaId = m2.MediaId, waitSeconds = 30 });
            Assert.Equal("failed", missingRefresh.State);
            Assert.Equal(AutomationProtocol.ErrorCodes.FileNotFound, missingRefresh.Error!.Code);
            WriteAvsScript("b.avs", 8, audio: false);

            // Relink replaces the path/frame count and is undoable like a user relink.
            var relink = await WaitJob(AutomationProtocol.Methods.MediaRelink,
                new { mediaId = m2.MediaId, path = "c.avs", waitSeconds = 30 });
            Assert.Equal("completed", relink.State);
            var relinked = relink.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!.Items.Single();
            Assert.Equal((cPath, "c.avs", 18, 18, true), (relinked.Path, relinked.FileName, relinked.FrameCount, relinked.Frames, relinked.Measured));
            state = await StateAsync(client);
            Assert.Equal(cPath, state.Media.Items.Single(m => m.Id == m2.MediaId).Path);
            Assert.Equal("Replace media", state.Undo.UndoLabel);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Undo)).Ok);
            state = await StateAsync(client);
            Assert.Equal(bPath, state.Media.Items.Single(m => m.Id == m2.MediaId).Path);
            Assert.Equal(8, state.Media.Items.Single(m => m.Id == m2.MediaId).FrameCount);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Redo)).Ok);
            state = await StateAsync(client);
            Assert.Equal(cPath, state.Media.Items.Single(m => m.Id == m2.MediaId).Path);

            // Relink refusals are job failures with specific codes.
            var sameRelink = await WaitJob(AutomationProtocol.Methods.MediaRelink,
                new { mediaId = m2.MediaId, path = "c.avs", waitSeconds = 30 });
            Assert.Equal("failed", sameRelink.State);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidState, sameRelink.Error!.Code);
            var missingRelink = await WaitJob(AutomationProtocol.Methods.MediaRelink,
                new { mediaId = m2.MediaId, path = "no-such.avs", waitSeconds = 30 });
            Assert.Equal(AutomationProtocol.ErrorCodes.FileNotFound, missingRelink.Error!.Code);
            File.WriteAllText(Path.Combine(_dir.FullName, "library.avsi"), "function Foo() { return last }");
            var avsiRelink = await WaitJob(AutomationProtocol.Methods.MediaRelink,
                new { mediaId = m2.MediaId, path = "library.avsi", waitSeconds = 30 });
            Assert.Equal("failed", avsiRelink.State);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, avsiRelink.Error!.Code);
            Assert.Contains(".avsi", avsiRelink.Error.Message);
            var kindRelink = await WaitJob(AutomationProtocol.Methods.MediaRelink,
                new { mediaId = "img1", path = "c.avs", waitSeconds = 30 });
            Assert.Equal("failed", kindRelink.State);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, kindRelink.Error!.Code);
            Assert.Contains("image", kindRelink.Error.Message);
            var importedD = await WaitJob(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { "d.avs" }, waitSeconds = 30 });
            string m3Id = importedD.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!.MediaIds.Single();
            var duplicateRelink = await WaitJob(AutomationProtocol.Methods.MediaRelink,
                new { mediaId = m2.MediaId, path = "d.avs", waitSeconds = 30 });
            Assert.Equal("failed", duplicateRelink.State);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, duplicateRelink.Error!.Code);
            Assert.Contains("already in the project", duplicateRelink.Error.Message);

            // Audio replacement is synchronous, validates both items, and no-ops without a revision bump.
            var setReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = m1.MediaId });
            Assert.True(setReplacement.Ok, setReplacement.Error?.Message);
            var setResult = setReplacement.Data!.Value.Deserialize<MediaAudioReplacementResult>(AutomationProtocol.Json)!;
            Assert.Equal(m1.MediaId, setResult.AudioReplacementId);
            long afterSet = setResult.Revisions.ProjectRevision;
            var repeatReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = m1.MediaId });
            Assert.True(repeatReplacement.Ok);
            Assert.Equal(afterSet, repeatReplacement.Data!.Value.Deserialize<MediaAudioReplacementResult>(AutomationProtocol.Json)!.Revisions.ProjectRevision);
            var clearReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = (string?)null });
            Assert.True(clearReplacement.Ok);
            Assert.Null(clearReplacement.Data!.Value.Deserialize<MediaAudioReplacementResult>(AutomationProtocol.Json)!.AudioReplacementId);
            Assert.True(clearReplacement.Data!.Value.TryGetProperty("audioReplacementId", out var clearedProperty));
            Assert.Equal(JsonValueKind.Null, clearedProperty.ValueKind);
            var missingReplacementId = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = "m99" });
            Assert.False(missingReplacementId.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ItemNotFound, missingReplacementId.Error!.Code);
            Assert.Equal("m99", missingReplacementId.Error.Details!.Value.GetProperty("replacementId").GetString());
            Assert.False(missingReplacementId.Error.Details!.Value.TryGetProperty("mediaId", out _));
            var missingTargetId = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = "m99", replacementId = m2.MediaId });
            Assert.False(missingTargetId.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ItemNotFound, missingTargetId.Error!.Code);
            Assert.Equal("m99", missingTargetId.Error.Details!.Value.GetProperty("mediaId").GetString());
            var selfReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = m2.MediaId });
            Assert.False(selfReplacement.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, selfReplacement.Error!.Code);
            var silentReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = m3Id });
            Assert.False(silentReplacement.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, silentReplacement.Error!.Code);
            var audioTargetReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = "aud1", replacementId = m1.MediaId });
            Assert.False(audioTargetReplacement.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, audioTargetReplacement.Error!.Code);

            var replacementByAudio = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId, replacementId = "aud1" });
            Assert.True(replacementByAudio.Ok);
            var removeAudioUnused = await client.SendRequestAsync(AutomationProtocol.Methods.MediaRemove,
                new { mediaId = "aud1" });
            Assert.False(removeAudioUnused.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidState, removeAudioUnused.Error!.Code);
            var audioUses = removeAudioUnused.Error.Details!.Value.GetProperty("affected").EnumerateArray().ToList();
            Assert.Contains(audioUses, u => u.GetProperty("kind").GetString() == "audioReplacement" &&
                u.GetProperty("itemId").GetString() == m2.MediaId &&
                (!u.TryGetProperty("timelineId", out var useTimeline) || useTimeline.ValueKind == JsonValueKind.Null));
            var removeAudio = await client.SendRequestAsync(AutomationProtocol.Methods.MediaRemove,
                new { mediaId = "aud1", removeUses = true });
            Assert.True(removeAudio.Ok, removeAudio.Error?.Message);
            var removeAudioResult = removeAudio.Data!.Value.Deserialize<MediaRemoveResult>(AutomationProtocol.Json)!;
            Assert.True(removeAudioResult.Removed);
            Assert.Equal(1, removeAudioResult.Uses);
            state = await StateAsync(client);
            Assert.DoesNotContain(state.Media.Items, m => m.Id == "aud1");
            Assert.Null(state.Media.Items.Single(m => m.Id == m2.MediaId).AudioReplacementId);

            // Removing used media needs removeUses: true; undo restores the media and its uses.
            var refusedRemove = await client.SendRequestAsync(AutomationProtocol.Methods.MediaRemove,
                new { mediaId = m2.MediaId });
            Assert.False(refusedRemove.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidState, refusedRemove.Error!.Code);
            var uses = refusedRemove.Error.Details!.Value.GetProperty("affected").EnumerateArray().ToList();
            Assert.Contains(uses, u => u.GetProperty("kind").GetString() == "segment" &&
                u.GetProperty("itemId").GetString() == clipId && u.GetProperty("timelineId").GetString() == "root");
            Assert.Contains(uses, u => u.GetProperty("kind").GetString() == "overlay" &&
                u.GetProperty("itemId").GetString() == overlayId);
            var removed = await client.SendRequestAsync(AutomationProtocol.Methods.MediaRemove,
                new { mediaId = m2.MediaId, removeUses = true });
            Assert.True(removed.Ok, removed.Error?.Message);
            var removedResult = removed.Data!.Value.Deserialize<MediaRemoveResult>(AutomationProtocol.Json)!;
            Assert.Equal(2, removedResult.Uses);
            Assert.True(removedResult.Removed);
            state = await StateAsync(client);
            Assert.DoesNotContain(state.Media.Items, m => m.Id == m2.MediaId);
            Assert.DoesNotContain(state.Timelines.Single(t => t.Id == "root").Main, s => s.Id == clipId);
            Assert.DoesNotContain(state.Timelines.Single(t => t.Id == "root").Overlays, o => o.Id == overlayId);
            Assert.Equal("Remove media", state.Undo.UndoLabel);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Undo)).Ok);
            state = await StateAsync(client);
            Assert.Contains(state.Media.Items, m => m.Id == m2.MediaId && m.Path == cPath);
            Assert.Contains(state.Timelines.Single(t => t.Id == "root").Main, s => s.Id == clipId);
            Assert.Contains(state.Timelines.Single(t => t.Id == "root").Overlays, o => o.Id == overlayId);

            // Unknown/removed parameters fail consistently.
            var badImport = await client.SendRequestAsync(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { "a.avs" }, bogus = true });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badImport.Error!.Code);
            var emptyImport = await client.SendRequestAsync(AutomationProtocol.Methods.MediaImport,
                new { paths = Array.Empty<string>() });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, emptyImport.Error!.Code);
            var badWait = await client.SendRequestAsync(AutomationProtocol.Methods.JobStatus,
                new { jobId = importJob.JobId, waitSeconds = -1 });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badWait.Error!.Code);
            var missingReplacement = await client.SendRequestAsync(AutomationProtocol.Methods.MediaSetAudioReplacement,
                new { mediaId = m2.MediaId });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, missingReplacement.Error!.Code);
            var badRemove = await client.SendRequestAsync(AutomationProtocol.Methods.MediaRemove,
                new { mediaId = m2.MediaId, bogus = 1 });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badRemove.Error!.Code);

            // The stdio bridge forwards the media/job tools with the same envelope.
            var bridgeImport = await bridge.CallToolAsync("media_import",
                Args(("paths", new[] { "a.avs" }), ("waitSeconds", 30)));
            Assert.NotEqual(true, bridgeImport.IsError);
            var bridgeImportData = ParseEnvelope(bridgeImport).GetProperty("data");
            Assert.Equal("completed", bridgeImportData.GetProperty("state").GetString());
            Assert.Equal("mediaImport", bridgeImportData.GetProperty("kind").GetString());
            string bridgeJobId = bridgeImportData.GetProperty("jobId").GetString()!;
            var bridgeStatus = await bridge.CallToolAsync("job_status", Args(("jobId", bridgeJobId), ("waitSeconds", 0)));
            Assert.NotEqual(true, bridgeStatus.IsError);
            Assert.Equal("completed", ParseEnvelope(bridgeStatus).GetProperty("data").GetProperty("state").GetString());
            var bridgeRefresh = await bridge.CallToolAsync("media_refresh",
                Args(("mediaId", m1.MediaId), ("waitSeconds", 30)));
            Assert.NotEqual(true, bridgeRefresh.IsError);
            Assert.Equal("mediaRefresh", ParseEnvelope(bridgeRefresh).GetProperty("data").GetProperty("kind").GetString());
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    }, 120);

    [Fact]
    public void IdsAreNotRecycledAcrossRemovalAndProjectNew() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-ids");
        string projectPath = Path.Combine(_dir.FullName, "ids.avsproj");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            UseProject(window, SampleProject(), projectPath);
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);

            // Deleting s1 and adding a blank in the same batch must not reuse the freed id.
            var deleteAdd = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[]
                {
                    Op("main.delete", ("segmentId", "s1")),
                    Op("main.add_blank", ("length", 5)),
                },
            });
            Assert.True(deleteAdd.Ok, deleteAdd.Error?.Message + " " + deleteAdd.Error?.Details);
            var deleteAddResult = deleteAdd.Data!.Value.Deserialize<ApplyOperationsResult>(AutomationProtocol.Json)!;
            Assert.Contains("s1", deleteAddResult.DeletedIds);
            Assert.DoesNotContain("s1", deleteAddResult.CreatedIds);
            string newSegmentId = deleteAddResult.Operations[1].SegmentId!;
            Assert.NotEqual("s1", newSegmentId);

            string script = WriteAvsScript("id-reuse.avs", 6, audio: false);
            var firstImport = await client.SendRequestAsync(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { script }, waitSeconds = 30 });
            Assert.True(firstImport.Ok, firstImport.Error?.Message);
            var firstJob = JsonSerializer.Deserialize<JobState>(firstImport.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("completed", firstJob.State);
            string firstMediaId = firstJob.Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!.MediaIds.Single();

            // Removing unused media and importing the same file adds a new item with a fresh id.
            var remove = await client.SendRequestAsync(AutomationProtocol.Methods.MediaRemove,
                new { mediaId = firstMediaId, removeUses = true });
            Assert.True(remove.Ok, remove.Error?.Message);
            var secondImport = await client.SendRequestAsync(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { script }, waitSeconds = 30 });
            Assert.True(secondImport.Ok, secondImport.Error?.Message);
            string secondMediaId = JsonSerializer.Deserialize<JobState>(secondImport.Data!.Value.GetRawText(), AutomationProtocol.Json)!
                .Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!.MediaIds.Single();
            Assert.NotEqual(firstMediaId, secondMediaId);

            // project_new discards the project but must not reset the process id counters.
            var created = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectNew,
                new { discardUnsaved = true });
            Assert.True(created.Ok, created.Error?.Message);
            var thirdImport = await client.SendRequestAsync(AutomationProtocol.Methods.MediaImport,
                new { paths = new[] { script }, waitSeconds = 30 });
            Assert.True(thirdImport.Ok, thirdImport.Error?.Message);
            string thirdMediaId = JsonSerializer.Deserialize<JobState>(thirdImport.Data!.Value.GetRawText(), AutomationProtocol.Json)!
                .Result!.Value.Deserialize<MediaJobResult>(AutomationProtocol.Json)!.MediaIds.Single();
            Assert.NotEqual(firstMediaId, thirdMediaId);
            Assert.NotEqual(secondMediaId, thirdMediaId);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    }, 120);

    [Fact]
    public void ExportOptionsAndExportStartJobLifecycle() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-export");
        string projectPath = Path.Combine(_dir.FullName, "export.avsproj");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            string? ffmpeg = TestSourceTools.Ffmpeg();
            string? ffprobe = TestSourceTools.Ffprobe();
            string? qaac = TestSourceTools.Qaac();
            Tools.Settings = new AppSettings
            {
                FfmpegPath = ffmpeg ?? "",
                FfprobePath = ffprobe ?? "",
                QaacPath = qaac ?? "",
                Ffms2Path = TestSourceTools.Ffms2() ?? "",
                LsmashPath = TestSourceTools.Lsmash() ?? "",
            };
            UseProject(window, SampleProject(), projectPath);
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);
            var bridge = new BridgeSession(folder);

            var optionsResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ExportOptions);
            Assert.True(optionsResponse.Ok, optionsResponse.Error?.Message);
            var options = optionsResponse.Data!.Value.Deserialize<ExportOptionsResult>(AutomationProtocol.Json)!;
            Assert.Equal("video", options.Defaults.Type);
            Assert.Equal("x264", options.Defaults.Video);
            Assert.Equal("qaac", options.Defaults.Audio);
            Assert.Equal(new[] { "video", "audioOnly", "videoOnly" }, options.Types);
            Assert.Equal(new[] { "mp4", "mkv" }, options.Containers);
            Assert.NotEmpty(options.Presets);
            Assert.NotEmpty(options.Tunes);
            Assert.Equal(14, options.Mp3Bitrates.Count);
            Assert.Equal(5, options.VideoEncoders.Count);
            Assert.Equal(8, options.AudioEncoders.Count);
            var x264Option = options.VideoEncoders.Single(v => v.Encoder == "x264");
            Assert.Equal(("libx264", 0, 51), (x264Option.Name, x264Option.MinCrf, x264Option.MaxCrf));
            Assert.Equal(10, x264Option.Speeds.Count);
            var wavOption = options.AudioEncoders.Single(a => a.Encoder == "wav");
            Assert.Equal(new[] { 16, 24 }, wavOption.WavBitDepths);
            Assert.Equal(ffmpeg, options.Tools.Ffmpeg);
            Assert.Equal(ffprobe, options.Tools.Ffprobe);

            var bridgeOptions = await bridge.CallToolAsync("export_options", Args());
            Assert.NotEqual(true, bridgeOptions.IsError);
            Assert.Equal("x264", ParseEnvelope(bridgeOptions).GetProperty("data")
                .GetProperty("defaults").GetProperty("video").GetString());

            // Parameter/settings validation happens before tools or project checks.
            var badSetting = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { settings = new { bogus = 1 }, outputPath = "bad.mp4" });
            Assert.False(badSetting.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badSetting.Error!.Code);
            var snapshotFalse = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { snapshot = false, outputPath = "bad.mp4" });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, snapshotFalse.Error!.Code);
            var badBase = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { @base = "current", outputPath = "bad.mp4" });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badBase.Error!.Code);
            var missingOutput = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart, new { settings = new { } });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, missingOutput.Error!.Code);
            var badCrf = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { settings = new { crf = 99 }, outputPath = "bad.mp4" });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badCrf.Error!.Code);
            var badRange = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { outputPath = "bad.mp4", range = new { start = 5, end = 4 } });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badRange.Error!.Code);
            var badExportWait = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { outputPath = "bad.mp4", waitSeconds = -5 });
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badExportWait.Error!.Code);
            Assert.Null(Field(window, "_exportDialog"));

            if (ffmpeg == null || !FfmpegEncoders.Supports(ffmpeg, "libx264") || !FfmpegEncoders.Supports(ffmpeg, "aac"))
                return;

            async Task<JobState> StartExport(object parameters)
            {
                var response = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart, parameters);
                Assert.True(response.Ok, response.Error?.Message + " " + response.Error?.Details);
                return JsonSerializer.Deserialize<JobState>(response.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            }

            // Default base is clean defaults, not leftover UI settings; the visible window stays open.
            var videoOnlySettings = new Dictionary<string, object?>
            {
                ["type"] = "videoOnly", ["video"] = "x264", ["preset"] = "ultrafast", ["crf"] = 30,
            };
            var export1 = await StartExport(new
            {
                settings = videoOnlySettings, outputPath = "out1.mp4", waitSeconds = 120,
            });
            Assert.Equal(("export", "completed"), (export1.Kind, export1.State));
            Assert.Null(export1.Error);
            var result1 = export1.Result!.Value.Deserialize<ExportJobResult>(AutomationProtocol.Json)!;
            string out1 = Path.Combine(_dir.FullName, "out1.mp4");
            Assert.Equal((out1, "out1.mp4"), (result1.OutputPath, result1.FileName));
            Assert.True(File.Exists(out1));
            Assert.True(result1.Bytes > 0);
            Assert.Equal((0, 39, 40), (result1.StartFrame, result1.EndFrame, result1.FrameCount));
            Assert.Equal(40 / 30.0, result1.DurationSeconds, 6);
            Assert.Equal("videoOnly", result1.Settings.Type);
            Assert.Equal(("ultrafast", 30), (result1.Settings.Preset, result1.Settings.Crf));
            Assert.True(result1.ElapsedSeconds > 0);
            var dialog1 = (ExportDialog?)Field(window, "_exportDialog");
            Assert.NotNull(dialog1);
            Assert.True(dialog1!.IsVisible);
            Assert.True(dialog1.IsTerminal);
            Assert.False(dialog1.IsRunning);

            // Existing output needs overwrite: true; a completed auto-closes when a new export starts.
            var exists = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart,
                new { settings = videoOnlySettings, outputPath = "out1.mp4" });
            Assert.False(exists.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.TargetExists, exists.Error!.Code);
            var export2 = await StartExport(new
            {
                settings = videoOnlySettings, outputPath = "out1.mp4", overwrite = true,
                range = new { start = 0, end = 9 }, waitSeconds = 120,
            });
            Assert.Equal("completed", export2.State);
            var result2 = export2.Result!.Value.Deserialize<ExportJobResult>(AutomationProtocol.Json)!;
            Assert.Equal((0, 9, 10), (result2.StartFrame, result2.EndFrame, result2.FrameCount));
            Assert.Equal(10 / 30.0, result2.DurationSeconds, 6);
            var dialog2 = (ExportDialog?)Field(window, "_exportDialog");
            Assert.NotNull(dialog2);
            Assert.NotSame(dialog1, dialog2);
            Assert.False(dialog1.IsVisible);
            Assert.True(dialog2!.IsVisible);
            var state = await StateAsync(client);
            Assert.Empty(state.Jobs);

            // Invalid custom code is caught by loading the snapshot script before any job/window
            // replacement, so it returns scriptError rather than a failed audio-extraction job.
            var codeResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("project.update_custom_code", ("start", "BogusThing(")) },
            });
            Assert.True(codeResponse.Ok, codeResponse.Error?.Message);
            var scriptErrorExport = await client.SendRequestAsync(AutomationProtocol.Methods.ExportStart, new
            {
                settings = videoOnlySettings, outputPath = "out3.mp4", waitSeconds = 120,
            });
            Assert.False(scriptErrorExport.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ScriptError, scriptErrorExport.Error!.Code);
            string scriptErrorText = scriptErrorExport.Error.Message + " " + scriptErrorExport.Error.Details;
            Assert.True(scriptErrorText.Contains("BogusThing", StringComparison.OrdinalIgnoreCase) ||
                scriptErrorText.Contains("syntax", StringComparison.OrdinalIgnoreCase), scriptErrorText);
            Assert.False(File.Exists(Path.Combine(_dir.FullName, "out3.mp4")));
            Assert.Same(dialog2, Field(window, "_exportDialog"));
            Assert.True(dialog2.IsVisible);
            var clearResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("project.update_custom_code", ("start", (string?)null)) },
            });
            Assert.True(clearResponse.Ok, clearResponse.Error?.Message);
            var export4 = await StartExport(new
            {
                settings = videoOnlySettings, outputPath = "out4.mp4", waitSeconds = 120,
            });
            Assert.Equal("completed", export4.State);
            Assert.True(File.Exists(Path.Combine(_dir.FullName, "out4.mp4")));
            var dialog4 = (ExportDialog?)Field(window, "_exportDialog");
            Assert.NotNull(dialog4);
            Assert.NotSame(dialog2, dialog4);
            Assert.False(dialog2.IsVisible);
            Assert.True(dialog4!.IsVisible);

            var bridgeStatus = await bridge.CallToolAsync("job_status", Args(("jobId", export4.JobId), ("waitSeconds", 0)));
            Assert.NotEqual(true, bridgeStatus.IsError);
            Assert.Equal("completed", ParseEnvelope(bridgeStatus).GetProperty("data").GetProperty("state").GetString());
        }
        finally
        {
            if (Field(window, "_exportDialog") is ExportDialog openDialog)
            {
                try { openDialog.Close(); } catch { /* already closed */ }
            }
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    }, 240);

    private string WriteAvsScript(string fileName, int length, bool audio)
    {
        string path = Path.Combine(_dir.FullName, fileName);
        string video = $"BlankClip(length={length}, width=160, height=90, pixel_type=\"YV12\", fps=30, color=$112233)";
        string script = audio
            ? $"AudioDub({video}, Tone(length=0.5, channels=1, samplerate=48000))"
            : $"KillAudio({video})";
        File.WriteAllText(path, script);
        return path;
    }

    private static Dictionary<string, object?> Op(string name, params (string Key, object? Value)[] fields)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal) { ["op"] = name };
        foreach (var (key, value) in fields) d[key] = value;
        return d;
    }

    private static async Task<GetStateResult> StateAsync(AutomationClient client)
    {
        var response = await client.SendRequestAsync(AutomationProtocol.Methods.GetState);
        Assert.True(response.Ok, response.Error?.Message);
        return JsonSerializer.Deserialize<GetStateResult>(response.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
    }

    [Fact]
    public void ApplyOperationsDryRunAtomicUndoAndRevisionGuard() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-edit");
        string projectPath = Path.Combine(_dir.FullName, "edit.avsproj");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            UseProject(window, SampleProject(), projectPath);
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);
            var initial = await StateAsync(client);
            long initialRev = initial.Revisions.ProjectRevision;
            var sampleRoot = initial.Timelines.Single(x => x.Id == "root");

            var badMissing = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new { });
            Assert.False(badMissing.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badMissing.Error!.Code);
            var badUnknown = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
                bogus = 1,
            });
            Assert.False(badUnknown.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badUnknown.Error!.Code);
            Assert.Contains("Unknown parameter 'bogus'", badUnknown.Error.Message);
            var badEmpty = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations,
                new { operations = Array.Empty<object>() });
            Assert.False(badEmpty.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badEmpty.Error!.Code);
            var badOpField = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5), ("bogus", "last")) },
            });
            Assert.False(badOpField.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, badOpField.Error!.Code);
            Assert.Equal(0, badOpField.Error.Details!.Value.GetProperty("index").GetInt32());
            Assert.Contains("bogus", badOpField.Error.Message);

            var batch = new object[]
            {
                Op("main.add_blank", ("as", "b"), ("length", 15), ("color", "#112233"), ("index", 1)),
                Op("overlay.add_box", ("start", 0), ("length", 5), ("width", 40), ("height", 20),
                    ("x", 10), ("y", 20), ("boxColor", "#ABCDEF"), ("opacity", 0.5)),
                Op("text.add", ("start", 0), ("length", 5), ("text", "Hi"), ("x", 12), ("y", 14), ("haloColor", null)),
                Op("timeline.update", ("patch", new Dictionary<string, object?>
                {
                    ["fadeInFrames"] = 4,
                    ["fadeInColor"] = "#010203",
                })),
                Op("main.update_segment", ("segmentId", "s1"),
                    ("patch", new Dictionary<string, object?> { ["volume"] = 0.5, ["label"] = "One" })),
            };

            var dryResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations,
                new { operations = batch, label = "Batch test", dryRun = true });
            Assert.True(dryResponse.Ok, dryResponse.Error?.Message);
            var dry = JsonSerializer.Deserialize<ApplyOperationsResult>(
                dryResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(dry.DryRun);
            Assert.Equal("Batch test", dry.Label);
            Assert.Equal(3, dry.CreatedIds.Count);
            Assert.Contains("s1", dry.ChangedIds);
            Assert.Equal(5, dry.Operations.Count);
            Assert.StartsWith("s", dry.Operations[0].SegmentId);
            Assert.Equal("b", dry.Operations[0].Alias);
            Assert.Equal("root", dry.Operations[0].TimelineId);
            Assert.Equal(0, dry.Problems.ErrorCount);
            var afterDry = await StateAsync(client);
            var dryRoot = afterDry.Timelines.Single(x => x.Id == "root");
            Assert.Equal(sampleRoot.Main.Count, dryRoot.Main.Count);
            Assert.Equal(sampleRoot.Overlays.Count, dryRoot.Overlays.Count);
            Assert.Equal(sampleRoot.Texts.Count, dryRoot.Texts.Count);
            Assert.Equal(0, dryRoot.FadeInFrames);
            Assert.Equal(1.0, dryRoot.Main[0].Volume);
            Assert.Null(dryRoot.Main[0].Label);
            Assert.Equal(initialRev, afterDry.Revisions.ProjectRevision);
            Assert.False(afterDry.Undo.CanUndo);

            var wetResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations,
                new { operations = batch, label = "Batch test" });
            Assert.True(wetResponse.Ok, wetResponse.Error?.Message);
            var wet = JsonSerializer.Deserialize<ApplyOperationsResult>(
                wetResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.False(wet.DryRun);
            Assert.Equal("Batch test", wet.Label);
            Assert.Equal(3, wet.CreatedIds.Count);
            Assert.Contains("s1", wet.ChangedIds);
            Assert.Equal(0, wet.Problems.ErrorCount);
            var afterWet = await StateAsync(client);
            var root = afterWet.Timelines.Single(x => x.Id == "root");
            Assert.Equal(sampleRoot.Main.Count + 1, root.Main.Count);
            Assert.True(afterWet.Project.Dirty);
            Assert.True(afterWet.Revisions.ProjectRevision > initialRev);
            Assert.True(afterWet.Undo.CanUndo);
            Assert.Equal("Batch test", afterWet.Undo.UndoLabel);
            var blank = root.Main.Single(s => s.Id == wet.CreatedIds[0]);
            Assert.Equal(15, blank.Length);
            Assert.Equal("#112233", blank.BlankColor);
            Assert.Equal(1, root.Main.IndexOf(blank));
            var overlay = root.Overlays.Single(o => o.Id == wet.CreatedIds[1]);
            Assert.Equal("box", overlay.Kind);
            Assert.Equal("#ABCDEF", overlay.BoxColor);
            Assert.Equal(0.5, overlay.Opacity);
            var addedText = root.Texts.Single(t => t.Id == wet.CreatedIds[2]);
            Assert.Equal(("Hi", 12.0, 14.0, (string?)null), (addedText.Text, addedText.X, addedText.Y, addedText.HaloColor));
            Assert.Equal(4, root.FadeInFrames);
            Assert.Equal("#010203", root.FadeInColor);
            var s1 = root.Main.Single(s => s.Id == "s1");
            Assert.Equal(0.5, s1.Volume);
            Assert.Equal("One", s1.Label);

            var undoResponse = await client.SendRequestAsync(AutomationProtocol.Methods.Undo);
            Assert.True(undoResponse.Ok, undoResponse.Error?.Message);
            var undone = JsonSerializer.Deserialize<HistoryResult>(undoResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("Batch test", undone.Label);
            Assert.True(undone.Undo.CanRedo);
            var afterUndo = await StateAsync(client);
            var undoneRoot = afterUndo.Timelines.Single(x => x.Id == "root");
            Assert.Equal(sampleRoot.Main.Count, undoneRoot.Main.Count);
            Assert.Equal(0, undoneRoot.FadeInFrames);
            Assert.Equal(1.0, undoneRoot.Main[0].Volume);
            Assert.Null(undoneRoot.Main[0].Label);
            var redoResponse = await client.SendRequestAsync(AutomationProtocol.Methods.Redo);
            Assert.True(redoResponse.Ok, redoResponse.Error?.Message);
            var redone = JsonSerializer.Deserialize<HistoryResult>(redoResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("Batch test", redone.Label);
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);
            var staleUndo = await client.SendRequestAsync(AutomationProtocol.Methods.Undo, new { ifRevision = initialRev });
            Assert.False(staleUndo.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.RevisionMismatch, staleUndo.Error!.Code);
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);

            var current = await StateAsync(client);
            var mismatch = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
                label = "Second",
                ifRevision = initialRev,
            });
            Assert.False(mismatch.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.RevisionMismatch, mismatch.Error!.Code);
            Assert.Equal(current.Revisions.ProjectRevision,
                mismatch.Error.Details!.Value.GetProperty("projectRevision").GetInt64());
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);

            var second = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
                label = "Second",
                ifRevision = current.Revisions.ProjectRevision,
            });
            Assert.True(second.Ok, second.Error?.Message);
            Assert.Equal(4, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);
            Assert.Equal("Second", (await client.SendRequestAsync(AutomationProtocol.Methods.Undo)).Ok ? "Second" : "");
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Redo)).Ok);
            Assert.Equal(4, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Undo)).Ok);
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);

            var beforeFail = await StateAsync(client);
            var atomicFail = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_blank", ("length", 7)),
                    Op("main.update_segment", ("segmentId", "missing"),
                        ("patch", new Dictionary<string, object?> { ["volume"] = 0.2 })),
                },
            });
            Assert.False(atomicFail.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, atomicFail.Error!.Code);
            Assert.Equal(1, atomicFail.Error.Details!.Value.GetProperty("index").GetInt32());
            Assert.Equal("main.update_segment", atomicFail.Error.Details!.Value.GetProperty("op").GetString());
            Assert.False(atomicFail.Error.Details!.Value.GetProperty("partial").GetBoolean());
            var afterFail = await StateAsync(client);
            Assert.Equal(3, afterFail.Timelines.Single(x => x.Id == "root").Main.Count);
            Assert.Equal(beforeFail.Revisions.ProjectRevision, afterFail.Revisions.ProjectRevision);
            Assert.Equal("Batch test", afterFail.Undo.UndoLabel);

            var partial = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_blank", ("length", 7)),
                    Op("main.update_segment", ("segmentId", "missing"),
                        ("patch", new Dictionary<string, object?> { ["volume"] = 0.2 })),
                },
                atomic = false,
            });
            Assert.False(partial.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, partial.Error!.Code);
            Assert.True(partial.Error.Details!.Value.GetProperty("partial").GetBoolean());
            Assert.Equal("AI: add blank clip", (await StateAsync(client)).Undo.UndoLabel);
            Assert.Equal(4, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.Undo)).Ok);
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);

            var beforeDryFail = await StateAsync(client);
            var dryPartial = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_blank", ("length", 7)),
                    Op("main.update_segment", ("segmentId", "missing"),
                        ("patch", new Dictionary<string, object?> { ["volume"] = 0.2 })),
                },
                atomic = false,
                dryRun = true,
            });
            Assert.False(dryPartial.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, dryPartial.Error!.Code);
            Assert.False(dryPartial.Error.Details!.Value.GetProperty("partial").GetBoolean());
            var afterDryFail = await StateAsync(client);
            Assert.Equal(3, afterDryFail.Timelines.Single(x => x.Id == "root").Main.Count);
            Assert.Equal(beforeDryFail.Revisions.ProjectRevision, afterDryFail.Revisions.ProjectRevision);
            Assert.Equal(beforeDryFail.Undo.UndoLabel, afterDryFail.Undo.UndoLabel);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void SelectionPlayheadAndProjectLifecycle() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-life");
        string originalPath = Path.Combine(_dir.FullName, "life.avsproj");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            UseProject(window, SampleProject(), originalPath);
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);
            var initial = await StateAsync(client);

            var badPlayhead = await client.SendRequestAsync(AutomationProtocol.Methods.SetPlayhead, new { frame = -1 });
            Assert.False(badPlayhead.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badPlayhead.Error!.Code);
            var play = await client.SendRequestAsync(AutomationProtocol.Methods.SetPlayhead, new { frame = 15 });
            Assert.True(play.Ok, play.Error?.Message);
            var played = JsonSerializer.Deserialize<SetPlayheadResult>(play.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal((15, "root", 40), (played.Playhead.Frame, played.Playhead.TimelineId, played.Playhead.TimelineLength));
            Assert.True(played.Revisions.ViewRevision > initial.Revisions.ViewRevision);
            var clampedPlay = JsonSerializer.Deserialize<SetPlayheadResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.SetPlayhead, new { frame = 999 })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(39, clampedPlay.Playhead.Frame);

            var selected = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                items = new[] { new { kind = "segment", id = "s3" } },
            });
            Assert.True(selected.Ok, selected.Error?.Message);
            var sel = JsonSerializer.Deserialize<SelectResult>(selected.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(("segment", 1, "s3", "root"), (sel.Selection.Kind, sel.Selection.Index, sel.Selection.Id, sel.Selection.TimelineId));
            var clear = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new { clear = true });
            Assert.True(clear.Ok);
            Assert.Equal("none", JsonSerializer.Deserialize<SelectResult>(clear.Data!.Value.GetRawText(), AutomationProtocol.Json)!.Selection.Kind);
            var missing = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                items = new[] { new { kind = "segment", id = "does-not-exist" } },
            });
            Assert.False(missing.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ItemNotFound, missing.Error!.Code);
            Assert.Equal("segment", missing.Error.Details!.Value.GetProperty("kind").GetString());

            var multi = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                items = new object[] { new { kind = "segment", id = "s1" }, new { kind = "overlay", id = "o1" } },
            });
            Assert.True(multi.Ok, multi.Error?.Message);
            var multiSel = JsonSerializer.Deserialize<SelectResult>(multi.Data!.Value.GetRawText(), AutomationProtocol.Json)!.Selection;
            Assert.Equal(2, multiSel.Multi.Count);
            Assert.Contains(multiSel.Multi, s => s.Kind == "segment" && s.Id == "s1");
            Assert.Contains(multiSel.Multi, s => s.Kind == "overlay" && s.Id == "o1");
            var additive = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                items = new[] { new { kind = "text", id = "t1" } },
                additive = true,
            });
            Assert.True(additive.Ok);
            var additiveSel = JsonSerializer.Deserialize<SelectResult>(additive.Data!.Value.GetRawText(), AutomationProtocol.Json)!.Selection;
            Assert.Equal(3, additiveSel.Multi.Count);

            var groupSelect = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                timelineId = "g1",
                items = new[] { new { kind = "text", id = "t2" } },
            });
            Assert.True(groupSelect.Ok, groupSelect.Error?.Message);
            var groupedState = await StateAsync(client);
            Assert.Equal("g1", groupedState.CurrentTimeline);
            Assert.Equal(["g1"], groupedState.GroupPath);
            Assert.Equal("t2", groupedState.Selection.Id);
            Assert.Equal("g1", groupedState.Selection.TimelineId);
            var groupPlay = JsonSerializer.Deserialize<SetPlayheadResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.SetPlayhead, new { frame = 999 })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal((9, "g1", 10), (groupPlay.Playhead.Frame, groupPlay.Playhead.TimelineId, groupPlay.Playhead.TimelineLength));
            var rootSelect = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                timelineId = "root",
                items = new[] { new { kind = "segment", id = "s1" } },
            });
            Assert.True(rootSelect.Ok);
            var rootState = await StateAsync(client);
            Assert.Equal("root", rootState.CurrentTimeline);
            Assert.Equal("s1", rootState.Selection.Id);
            var noopSelect = await client.SendRequestAsync(AutomationProtocol.Methods.SelectItems, new
            {
                timelineId = "root",
                items = new[] { new { kind = "segment", id = "s1" } },
            });
            Assert.True(noopSelect.Ok);
            var noopResult = JsonSerializer.Deserialize<SelectResult>(noopSelect.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(rootState.Revisions.ViewRevision, noopResult.Revisions.ViewRevision);

            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
            })).Ok);
            var dirtyGuard = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectNew, new { });
            Assert.False(dirtyGuard.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ProjectDirty, dirtyGuard.Error!.Code);
            var badNew = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectNew, new
            {
                discardUnsaved = true,
                settings = new Dictionary<string, object?> { ["width"] = 641 },
            });
            Assert.False(badNew.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badNew.Error!.Code);
            Assert.Equal(originalPath, (await StateAsync(client)).Project.Path);
            var newResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectNew, new
            {
                discardUnsaved = true,
                settings = new Dictionary<string, object?>
                {
                    ["width"] = 640,
                    ["height"] = 360,
                    ["fps"] = "25",
                    ["pixelType"] = "yV24",
                    ["audioRate"] = 44100,
                    ["audioChannels"] = 1,
                    ["resizer"] = "PointResize",
                    ["defaultImageFrames"] = 40,
                },
            });
            Assert.True(newResponse.Ok, newResponse.Error?.Message);
            var newResult = JsonSerializer.Deserialize<ProjectActionResult>(
                newResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Null(newResult.Project.Path);
            Assert.False(newResult.Project.Dirty);
            Assert.False(newResult.Project.FormatPending);
            Assert.Null(newResult.ScriptPath);
            var newState = await StateAsync(client);
            Assert.Equal((640, 360, 25.0), (newState.Settings.Width, newState.Settings.Height, newState.Settings.Fps.Value));
            Assert.Equal(40, newState.Settings.DefaultImageFrames);
            Assert.Empty(newState.Timelines.Single(x => x.Id == "root").Main);
            var pendingResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectNew,
                new { matchFirstClip = true });
            Assert.True(pendingResponse.Ok, pendingResponse.Error?.Message);
            var pendingResult = JsonSerializer.Deserialize<ProjectActionResult>(
                pendingResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(pendingResult.Project.FormatPending);
            Assert.True((await StateAsync(client)).Project.FormatPending);
            var blockedAdd = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
            });
            Assert.False(blockedAdd.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, blockedAdd.Error!.Code);
            Assert.Equal("formatPending", blockedAdd.Error.Details!.Value.GetProperty("reason").GetString());
            var decideResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("project.update_settings", ("patch", new Dictionary<string, object?> { ["width"] = 640 })) },
            });
            Assert.True(decideResponse.Ok, decideResponse.Error?.Message);
            Assert.False((await StateAsync(client)).Project.FormatPending);
            Assert.False(newState.Undo.CanUndo);

            var untitledSave = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectSave);
            Assert.False(untitledSave.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidState, untitledSave.Error!.Code);
            string savePath = Path.Combine(_dir.FullName, "saved.avsproj");
            var save = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectSaveAs, new { path = savePath });
            Assert.True(save.Ok, save.Error?.Message);
            var saved = JsonSerializer.Deserialize<ProjectActionResult>(
                save.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(Path.GetFullPath(savePath), saved.Project.Path);
            Assert.False(saved.Project.Dirty);
            Assert.Equal(Path.ChangeExtension(Path.GetFullPath(savePath), ".avs"), saved.ScriptPath);
            Assert.True(File.Exists(savePath));
            Assert.True(File.Exists(saved.ScriptPath!));
            var existing = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectSaveAs, new { path = savePath });
            Assert.False(existing.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.TargetExists, existing.Error!.Code);
            var overwrite = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectSaveAs,
                new { path = savePath, overwrite = true });
            Assert.True(overwrite.Ok);

            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
            })).Ok);
            var normalSave = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectSave);
            Assert.True(normalSave.Ok, normalSave.Error?.Message);
            Assert.False((await StateAsync(client)).Project.Dirty);

            var other = new Project { Settings = new ProjectSettings { Width = 480, Height = 270, Fps = Rational.Fps30 } };
            other.Timeline.Main.Add(new Segment { Id = "m1", BlankColor = 0x000000, In = 0, Out = 9 });
            string otherPath = Path.Combine(_dir.FullName, "other.avsproj");
            ProjectFile.Save(other, otherPath);
            string corruptPath = Path.Combine(_dir.FullName, "corrupt.avsproj");
            File.WriteAllText(corruptPath, "not json");
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[] { Op("main.add_blank", ("length", 5)) },
            })).Ok);
            var dirtyOpen = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectOpen,
                new { path = otherPath });
            Assert.False(dirtyOpen.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ProjectDirty, dirtyOpen.Error!.Code);
            var relativeOpen = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectOpen,
                new { path = "other.avsproj", discardUnsaved = true });
            Assert.False(relativeOpen.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, relativeOpen.Error!.Code);
            var missingOpen = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectOpen,
                new { path = Path.Combine(_dir.FullName, "missing.avsproj"), discardUnsaved = true });
            Assert.False(missingOpen.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.FileNotFound, missingOpen.Error!.Code);
            var corruptOpen = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectOpen,
                new { path = corruptPath, discardUnsaved = true });
            Assert.False(corruptOpen.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ProjectLoadFailed, corruptOpen.Error!.Code);
            var open = await client.SendRequestAsync(AutomationProtocol.Methods.ProjectOpen,
                new { path = otherPath, discardUnsaved = true });
            Assert.True(open.Ok, open.Error?.Message);
            var openedState = await StateAsync(client);
            Assert.Equal(Path.GetFullPath(otherPath), openedState.Project.Path);
            Assert.Equal(480, openedState.Settings.Width);
            Assert.Equal("m1", openedState.Timelines.Single(x => x.Id == "root").Main.Single().Id);
            Assert.False(openedState.Project.Dirty);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void OperationsCoverCatalogAliasesUpdatesAndTrim() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-ops");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            var project = SampleProject();
            project.Settings.DefaultImageFrames = 20;
            project.Media.Add(new MediaItem { Id = "v1", Path = Path.Combine(_dir.FullName, "missing.mp4"), Kind = MediaKind.Video });
            project.Media.Add(new MediaItem { Id = "aud1", Path = Path.Combine(_dir.FullName, "missing.wav"), Kind = MediaKind.Audio });
            UseProject(window, project, Path.Combine(_dir.FullName, "ops.avsproj"));
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);

            var batch1 = new object[]
            {
                Op("main.add_media", ("as", "clip"), ("mediaId", "v1"), ("in", 0), ("out", 9),
                    ("index", 0), ("fit", "fill"), ("label", "Clip"), ("volume", 0.8)),
                Op("overlay.add_media", ("as", "ov"), ("mediaId", "v1"), ("start", 2), ("length", 5),
                    ("lane", 0), ("in", 1), ("x", 3), ("y", 4), ("width", 60), ("height", 40),
                    ("opacity", 0.8), ("fadeIn", 1), ("fadeOut", 2), ("mode", "add"), ("mask", "colorKey"),
                    ("keyColor", "#123456"), ("keyTolerance", 50), ("maskMediaId", "v1"), ("label", "ov")),
                Op("overlay.add_blur", ("as", "bl"), ("start", 0), ("length", 4), ("width", 30), ("height", 20),
                    ("x", 10), ("y", 12), ("blurStrength", 12), ("lane", 1), ("label", "blur")),
                Op("overlay.update", ("overlayId", "$ov"), ("patch", new Dictionary<string, object?>
                {
                    ["start"] = 3,
                    ["length"] = 6,
                    ["x"] = 20,
                    ["y"] = -5,
                    ["opacity"] = 0.4,
                    ["mode"] = "multiply",
                    ["mask"] = "alpha",
                    ["maskMediaId"] = null,
                    ["label"] = null,
                })),
                Op("text.add", ("as", "tx"), ("start", 0), ("length", 10), ("text", "Line1\r\nLine2"),
                    ("font", "Arial"), ("size", 24), ("color", "#FF0000"), ("haloColor", null),
                    ("bold", false), ("italic", true), ("align", 8), ("opacity", 0.5),
                    ("x", 1.5), ("y", -2.5), ("fadeIn", 1), ("fadeOut", 2)),
                Op("text.update", ("textId", "$tx"), ("patch", new Dictionary<string, object?>
                {
                    ["start"] = 1,
                    ["length"] = 8,
                    ["text"] = "Updated",
                    ["haloColor"] = "#00FF00",
                    ["x"] = null,
                    ["y"] = null,
                    ["align"] = 5,
                    ["color"] = "#00FF00",
                })),
                Op("audio.add", ("as", "au"), ("mediaId", "aud1"), ("start", 4), ("in", 2), ("length", 7),
                    ("lane", 2), ("volume", 0.7), ("mainVolume", 0.3), ("fadeIn", 1), ("fadeOut", 2), ("label", "VO")),
                Op("audio.update", ("audioId", "$au"), ("patch", new Dictionary<string, object?>
                {
                    ["start"] = 6,
                    ["in"] = 3,
                    ["length"] = 4,
                    ["lane"] = 1,
                    ["volume"] = 1.2,
                    ["mainVolume"] = 0.5,
                    ["fadeIn"] = 0,
                    ["fadeOut"] = 1,
                    ["label"] = null,
                })),
                Op("main.set_transition", ("segmentId", "s1"),
                    ("transition", new Dictionary<string, object?>
                    {
                        ["kind"] = "dissolve",
                        ["frames"] = 3,
                        ["color"] = "#123456",
                    })),
                Op("main.move", ("segmentId", "$clip"), ("toIndex", 1)),
            };
            var response = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations,
                new { operations = batch1, label = "Catalog" });
            Assert.True(response.Ok, response.Error?.Message + " " + response.Error?.Details);
            var result = JsonSerializer.Deserialize<ApplyOperationsResult>(
                response.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(5, result.CreatedIds.Count);
            string clipId = result.Operations[0].SegmentId!;
            string ovId = result.Operations[1].OverlayId!;
            string blId = result.Operations[2].OverlayId!;
            string txId = result.Operations[4].TextId!;
            string auId = result.Operations[6].AudioId!;

            var state = await StateAsync(client);
            var root = state.Timelines.Single(x => x.Id == "root");
            Assert.Equal(3, root.Main.Count);
            Assert.Equal(clipId, root.Main[1].Id);
            Assert.Equal((0, 9, "fill", "Clip", 0.8), (root.Main[1].In, root.Main[1].Out, root.Main[1].Fit, root.Main[1].Label, root.Main[1].Volume));
            Assert.Equal("dissolve", root.Main[0].TransitionOut!.Kind);
            Assert.Equal(3, root.Main[0].TransitionOut!.Frames);
            Assert.Equal("#123456", root.Main[0].TransitionOut!.Color);
            var ov = root.Overlays.Single(o => o.Id == ovId);
            Assert.Equal(("media", 3, 6, 1, 1, 20, -5, 60, 40, 0.4, 1, 2, "multiply", "alpha", null), (ov.Kind, ov.Start, ov.Length, ov.Lane, ov.In, ov.X, ov.Y, ov.Width!.Value, ov.Height!.Value, ov.Opacity, ov.FadeIn, ov.FadeOut, ov.Mode, ov.Mask, ov.Label));
            Assert.Equal("#123456", ov.KeyColor);
            Assert.Equal(50, ov.KeyTolerance);
            Assert.Null(ov.MaskMediaId);
            var blur = root.Overlays.Single(o => o.Id == blId);
            Assert.Equal(("blur", 12), (blur.Kind, blur.BlurStrength));
            var tx = root.Texts.Single(t => t.Id == txId);
            Assert.Equal(("Updated", 1, 8, "#00FF00", 5, (double?)null, (double?)null), (tx.Text, tx.Start, tx.Length, tx.Color, tx.Align, tx.X, tx.Y));
            Assert.Equal("#00FF00", tx.HaloColor);
            var au = Assert.Single(root.Audio);
            Assert.Equal(auId, au.Id);
            Assert.Equal((6, 3, 4, 9, 1, 1.2, 0.5, 0, 1, (string?)null), (au.Start, au.In, au.Length, au.End, au.Lane, au.Volume, au.MainVolume, au.FadeIn, au.FadeOut, au.Label));

            var batch2 = new object[]
            {
                Op("main.split", ("as", "sp"), ("frame", 5)),
                Op("main.delete", ("segmentId", "$sp")),
                Op("overlay.delete", ("overlayId", blId)),
                Op("text.delete", ("textId", txId)),
                Op("audio.delete", ("audioId", auId)),
                Op("main.trim_before", ("frame", 2), ("includeOtherLanes", false)),
            };
            var response2 = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations,
                new { operations = batch2, label = "Cleanup" });
            Assert.True(response2.Ok, response2.Error?.Message + " " + response2.Error?.Details);
            var result2 = JsonSerializer.Deserialize<ApplyOperationsResult>(
                response2.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(2, result2.Operations[0].SplitSegmentIds.Count);
            Assert.Contains(result2.Operations[0].SplitSegmentIds[1], result2.DeletedIds);
            Assert.Equal(4, result2.DeletedIds.Count);
            Assert.Contains(result2.Operations[5].Warnings, w => w.Contains("includeOtherLanes is false"));
            Assert.NotEmpty(result2.Operations[5].ChangedIds);
            var state2 = await StateAsync(client);
            var root2 = state2.Timelines.Single(x => x.Id == "root");
            Assert.Equal(3, root2.Main.Count);
            Assert.Equal(3, root2.Main[0].Length);
            Assert.DoesNotContain(root2.Overlays, o => o.Id == blId);
            Assert.DoesNotContain(root2.Texts, t => t.Id == txId);
            Assert.Empty(root2.Audio);
            Assert.Contains(root2.Overlays, o => o.Id == ovId);

            var globalTimeline = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[]
                {
                    Op("project.update_settings", ("timelineId", "root"), ("patch", new Dictionary<string, object?> { ["width"] = 640 })),
                },
            });
            Assert.False(globalTimeline.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, globalTimeline.Error!.Code);
            Assert.Equal("invalidParams", globalTimeline.Error.Details!.Value.GetProperty("reason").GetString());

            var settingsResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new[]
                {
                    Op("project.update_settings", ("patch", new Dictionary<string, object?>
                    {
                        ["width"] = 640,
                        ["height"] = 360,
                        ["resizer"] = "Spline36Resize",
                        ["borderColor"] = "#102030",
                        ["defaultImageFrames"] = 25,
                    })),
                },
            });
            Assert.True(settingsResponse.Ok, settingsResponse.Error?.Message + " " + settingsResponse.Error?.Details);
            var scaled = await StateAsync(client);
            Assert.Equal((640, 360, "Spline36Resize", "#102030", 25),
                (scaled.Settings.Width, scaled.Settings.Height, scaled.Settings.Resizer, scaled.Settings.BorderColor, scaled.Settings.DefaultImageFrames));
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void GroupingNavigationUngroupAndEmptyGroup() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-groups");
        string projectPath = Path.Combine(_dir.FullName, "groups.avsproj");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            var project = new Project
            {
                Settings = new ProjectSettings
                {
                    Width = 320, Height = 180, Fps = Rational.Fps30,
                    PixelType = PixelType.YV12, SourceLoader = SourceLoader.FFMS2,
                },
            };
            project.Media.Add(new MediaItem { Id = "aud1", Path = Path.Combine(_dir.FullName, "missing.wav"), Kind = MediaKind.Audio });
            project.Timeline.Main.Add(new Segment { Id = "sA", BlankColor = 0x111111, In = 0, Out = 9 });
            project.Timeline.Main.Add(new Segment { Id = "sB", BlankColor = 0x222222, In = 0, Out = 9 });
            project.Timeline.Main.Add(new Segment { Id = "sC", BlankColor = 0x333333, In = 0, Out = 4 });
            project.Timeline.Overlays.Add(new OverlayItem { Id = "oInner", Kind = OverlayKind.Box, Start = 2, Length = 4, Width = 10, Height = 10, X = 1, Y = 2 });
            project.Timeline.Overlays.Add(new OverlayItem { Id = "oOver", Kind = OverlayKind.Box, Start = 18, Length = 5, Width = 10, Height = 10, X = 3, Y = 4 });
            project.Timeline.Overlays.Add(new OverlayItem { Id = "oStay", Kind = OverlayKind.Box, Start = 20, Length = 2, Width = 10, Height = 10 });
            project.Timeline.Texts.Add(new TextItem { Id = "tA", Text = "A", Start = 0, Length = 5 });
            project.Timeline.Audio.Add(new AudioClip { Id = "aA", MediaId = "aud1", Start = 1, In = 0, Out = 4 });
            UseProject(window, project, projectPath);
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);

            var invalidPlan = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_group", ("segmentIds", new[] { "sA", "sC" })),
                },
            });
            Assert.False(invalidPlan.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, invalidPlan.Error!.Code);
            Assert.Contains("next to each other", invalidPlan.Error.Message);
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);

            var dryResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_group", ("as", "grp"), ("segmentIds", new[] { "sA", "sB" }),
                        ("overlayIds", new[] { "oInner", "oOver" }), ("textIds", new[] { "tA" }),
                        ("audioIds", new[] { "aA" }), ("label", "Scene Group")),
                },
                dryRun = true,
            });
            Assert.True(dryResponse.Ok, dryResponse.Error?.Message);
            var dry = JsonSerializer.Deserialize<ApplyOperationsResult>(
                dryResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(dry.DryRun);
            var dryOutcome = Assert.Single(dry.Operations);
            Assert.StartsWith("s", dryOutcome.SegmentId);
            Assert.StartsWith("g", dryOutcome.GroupId);
            Assert.Single(dryOutcome.Warnings, w => w.Contains("past the selected video"));
            Assert.Equal(3, (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Main.Count);

            var groupedResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_group", ("as", "grp"), ("segmentIds", new[] { "sA", "sB" }),
                        ("overlayIds", new[] { "oInner", "oOver" }), ("textIds", new[] { "tA" }),
                        ("audioIds", new[] { "aA" }), ("label", "Scene Group")),
                },
                label = "Group clips",
            });
            Assert.True(groupedResponse.Ok, groupedResponse.Error?.Message + " " + groupedResponse.Error?.Details);
            var grouped = JsonSerializer.Deserialize<ApplyOperationsResult>(
                groupedResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            var groupOutcome = Assert.Single(grouped.Operations);
            string groupClipId = groupOutcome.SegmentId!;
            string groupId = groupOutcome.GroupId!;
            Assert.Equal("grp", groupOutcome.Alias);
            Assert.Contains(groupClipId, grouped.CreatedIds);
            foreach (string id in new[] { "sA", "sB", "oInner", "oOver", "tA", "aA" })
                Assert.Contains(id, grouped.ChangedIds);
            Assert.Contains(groupOutcome.Warnings, w => w.Contains("past the selected video"));

            var groupedState = await StateAsync(client);
            var root = groupedState.Timelines.Single(x => x.Id == "root");
            Assert.Equal(2, root.Main.Count);
            Assert.Equal(groupClipId, root.Main[0].Id);
            Assert.Equal((groupId, "Scene Group", true, 0, 19, 20),
                (root.Main[0].GroupId, root.Main[0].Label, root.Main[0].IsGroup, root.Main[0].In, root.Main[0].Out, root.Main[0].Length));
            Assert.Equal("oStay", Assert.Single(root.Overlays).Id);
            Assert.Empty(root.Texts);
            Assert.Empty(root.Audio);
            var inner = groupedState.Timelines.Single(x => x.Id == groupId);
            Assert.Equal([groupId], inner.Path);
            Assert.Equal(["sA", "sB"], inner.Main.Select(s => s.Id));
            Assert.Equal(20, inner.Length);
            var innerOver = inner.Overlays.Single(o => o.Id == "oOver");
            Assert.Equal((18, 2, 19), (innerOver.Start, innerOver.Length, innerOver.End));
            Assert.Equal("oInner", inner.Overlays.Single(o => o.Id == "oInner").Id);
            Assert.Equal("tA", Assert.Single(inner.Texts).Id);
            var innerAudio = Assert.Single(inner.Audio);
            Assert.Equal(("aA", 1, 5), (innerAudio.Id, innerAudio.Start, innerAudio.Length));

            // Open by group id maps the root playhead into the group; clearing back maps it out again.
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.SetPlayhead, new { frame = 12 })).Ok);
            long beforeOpenView = (await StateAsync(client)).Revisions.ViewRevision;
            var openResponse = await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { groupId });
            Assert.True(openResponse.Ok, openResponse.Error?.Message);
            var opened = JsonSerializer.Deserialize<GroupNavigationResult>(
                openResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(groupId, opened.CurrentTimeline);
            Assert.Equal([groupId], opened.GroupPath);
            Assert.Equal((12, groupId, 20), (opened.Playhead.Frame, opened.Playhead.TimelineId, opened.Playhead.TimelineLength));
            Assert.True(opened.Revisions.ViewRevision > beforeOpenView);
            var openState = await StateAsync(client);
            Assert.Equal(groupId, openState.CurrentTimeline);
            Assert.Equal([groupId], openState.GroupPath);

            long openView = openState.Revisions.ViewRevision;
            var reopen = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { groupId })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(openView, reopen.Revisions.ViewRevision);

            // Nested grouping inside the open group, then opening the nested group by its unique path.
            var nestedResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_group", ("segmentIds", new[] { "sA" }), ("label", "Nested Group")),
                },
                label = "Nested group",
            });
            Assert.True(nestedResponse.Ok, nestedResponse.Error?.Message + " " + nestedResponse.Error?.Details);
            var nested = JsonSerializer.Deserialize<ApplyOperationsResult>(
                nestedResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            string nestedClipId = Assert.Single(nested.Operations).SegmentId!;
            string nestedGroupId = Assert.Single(nested.Operations).GroupId!;

            var closeAll = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.CloseGroup, new { all = true })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal("root", closeAll.CurrentTimeline);
            Assert.Empty(closeAll.GroupPath);
            Assert.Equal(12, closeAll.Playhead.Frame);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.SetPlayhead, new { frame = 5 })).Ok);
            var openNested = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { groupId = nestedGroupId })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(nestedGroupId, openNested.CurrentTimeline);
            Assert.Equal([groupId, nestedGroupId], openNested.GroupPath);
            Assert.Equal(5, openNested.Playhead.Frame);
            var closeOne = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.CloseGroup, new { })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(groupId, closeOne.CurrentTimeline);
            Assert.Equal([groupId], closeOne.GroupPath);
            Assert.Equal(5, closeOne.Playhead.Frame);
            var closeToRoot = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.CloseGroup, new { })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal("root", closeToRoot.CurrentTimeline);
            var rootView = closeToRoot.Revisions.ViewRevision;
            var closeRootAgain = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.CloseGroup, new { })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(rootView, closeRootAgain.Revisions.ViewRevision);

            var openBySegment = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { segmentId = groupClipId })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(groupId, openBySegment.CurrentTimeline);
            Assert.Equal(5, openBySegment.Playhead.Frame);
            var openNestedBySegment = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { segmentId = nestedClipId })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(nestedGroupId, openNestedBySegment.CurrentTimeline);
            Assert.Equal([groupId, nestedGroupId], openNestedBySegment.GroupPath);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.CloseGroup, new { all = true })).Ok);

            var unknownGroup = await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { groupId = "nope" });
            Assert.False(unknownGroup.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.TimelineNotFound, unknownGroup.Error!.Code);
            var unknownSegment = await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { segmentId = "missing" });
            Assert.False(unknownSegment.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.ItemNotFound, unknownSegment.Error!.Code);
            var notGroup = await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { segmentId = "sC" });
            Assert.False(notGroup.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidState, notGroup.Error!.Code);
            var bothOpenArgs = await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup,
                new { groupId, segmentId = groupClipId });
            Assert.False(bothOpenArgs.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, bothOpenArgs.Error!.Code);

            // Ungroup refuses with Edits.CanUngroup's structured reason until speed/custom code are reset.
            var trimGroup = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.update_segment", ("segmentId", groupClipId),
                        ("patch", new Dictionary<string, object?> { ["speed"] = 2.0 })),
                },
            });
            Assert.True(trimGroup.Ok, trimGroup.Error?.Message);
            var cannotTrimmed = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("main.ungroup", ("segmentId", groupClipId)) },
            });
            Assert.False(cannotTrimmed.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, cannotTrimmed.Error!.Code);
            Assert.Equal("invalidState", cannotTrimmed.Error.Details!.Value.GetProperty("reason").GetString());
            Assert.Contains("speed change", cannotTrimmed.Error.Message);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.update_segment", ("segmentId", groupClipId),
                        ("patch", new Dictionary<string, object?> { ["speed"] = 1.0, ["customCode"] = "Invert()" })),
                },
            })).Ok);
            var cannotCode = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("main.ungroup", ("segmentId", groupClipId)) },
            });
            Assert.False(cannotCode.Ok);
            Assert.Contains("custom code", cannotCode.Error!.Message);
            Assert.True((await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.update_segment", ("segmentId", groupClipId),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = null })),
                },
            })).Ok);
            var ungroupResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("main.ungroup", ("segmentId", groupClipId)) },
            });
            Assert.True(ungroupResponse.Ok, ungroupResponse.Error?.Message + " " + ungroupResponse.Error?.Details);
            var ungrouped = JsonSerializer.Deserialize<ApplyOperationsResult>(
                ungroupResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            var ungroupOutcome = Assert.Single(ungrouped.Operations);
            Assert.Equal(groupClipId, ungroupOutcome.SegmentId);
            Assert.Equal(groupId, ungroupOutcome.GroupId);
            Assert.Contains(groupClipId, ungrouped.DeletedIds);
            foreach (string id in new[] { nestedClipId, "sB", "oInner", "oOver", "tA", "aA" })
                Assert.Contains(id, ungrouped.ChangedIds);
            var afterUngroup = await StateAsync(client);
            var rootAfter = afterUngroup.Timelines.Single(x => x.Id == "root");
            Assert.Equal([nestedClipId, "sB", "sC"], rootAfter.Main.Select(s => s.Id));
            Assert.Contains(rootAfter.Overlays, o => o.Id == "oInner" && o.Start == 2);
            Assert.Contains(rootAfter.Overlays, o => o.Id == "oOver" && o.Start == 18 && o.Length == 2);
            Assert.Contains(rootAfter.Overlays, o => o.Id == "oStay" && o.Start == 20);
            Assert.Contains(rootAfter.Texts, t => t.Id == "tA" && t.Start == 0);
            Assert.Contains(rootAfter.Audio, a => a.Id == "aA" && a.Start == 1);
            Assert.DoesNotContain(afterUngroup.Timelines, t => t.Id == groupId);
            Assert.Contains(afterUngroup.Timelines, t => t.Id == nestedGroupId);

            // Empty group creation, custom length/index/label, defaults, label collision and open.
            var emptyOne = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_group", ("index", 0), ("length", 12), ("label", "Empty Group")),
                },
            });
            Assert.True(emptyOne.Ok, emptyOne.Error?.Message + " " + emptyOne.Error?.Details);
            var emptyOutcome = JsonSerializer.Deserialize<ApplyOperationsResult>(
                emptyOne.Data!.Value.GetRawText(), AutomationProtocol.Json)!.Operations[0];
            string emptyClipId = emptyOutcome.SegmentId!;
            string emptyGroupId = emptyOutcome.GroupId!;
            var defaultEmpty = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("main.add_group", ("length", 7)) },
            });
            Assert.True(defaultEmpty.Ok, defaultEmpty.Error?.Message + " " + defaultEmpty.Error?.Details);
            var defaultOutcome = JsonSerializer.Deserialize<ApplyOperationsResult>(
                defaultEmpty.Data!.Value.GetRawText(), AutomationProtocol.Json)!.Operations[0];
            var afterEmpty = await StateAsync(client);
            var rootEmpty = afterEmpty.Timelines.Single(x => x.Id == "root");
            var emptyClip = rootEmpty.Main.Single(s => s.Id == emptyClipId);
            Assert.Equal(("Empty Group", 0, 11, 12), (emptyClip.Label, emptyClip.In, emptyClip.Out, emptyClip.Length));
            Assert.Equal(0, rootEmpty.Main.IndexOf(emptyClip));
            var emptyTimeline = afterEmpty.Timelines.Single(t => t.Id == emptyGroupId);
            Assert.Empty(emptyTimeline.Main);
            Assert.StartsWith("Group ", rootEmpty.Main.Single(s => s.Id == defaultOutcome.SegmentId).Label);
            Assert.Equal(7, rootEmpty.Main.Single(s => s.Id == defaultOutcome.SegmentId).Length);
            var duplicateLabel = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("main.add_group", ("label", "Empty Group")) },
            });
            Assert.False(duplicateLabel.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, duplicateLabel.Error!.Code);
            Assert.Contains("already named", duplicateLabel.Error.Message);
            var openEmpty = JsonSerializer.Deserialize<GroupNavigationResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.OpenGroup, new { groupId = emptyGroupId })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!;
            Assert.Equal(emptyGroupId, openEmpty.CurrentTimeline);
            Assert.Equal((0, emptyGroupId, 0), (openEmpty.Playhead.Frame, openEmpty.Playhead.TimelineId, openEmpty.Playhead.TimelineLength));
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void CustomCodeAndMotionOperations() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-adv");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            var project = SampleProject();
            project.Media.Add(new MediaItem { Id = "aud1", Path = Path.Combine(_dir.FullName, "missing.wav"), Kind = MediaKind.Audio });
            UseProject(window, project, Path.Combine(_dir.FullName, "adv.avsproj"));
            Assert.True(window.StartAutomationServer(folder));
            var info = Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info;
            using var client = await AutomationClient.ConnectAsync(info);

            var customResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("project.update_custom_code", ("start", "# start code"), ("end", "# end code")),
                    Op("main.update_segment", ("segmentId", "s1"),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = "Invert()" })),
                    Op("overlay.update", ("overlayId", "o1"),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = "Blur(1)" })),
                    Op("text.add", ("as", "tx"), ("start", 0), ("length", 3), ("text", "X"), ("customCode", "TextFx()")),
                    Op("audio.add", ("as", "au"), ("mediaId", "aud1"), ("start", 0), ("in", 0), ("length", 4), ("customCode", "AudioFx()")),
                    Op("text.update", ("textId", "t1"),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = "OldFx()" })),
                },
                label = "Custom code",
            });
            Assert.True(customResponse.Ok, customResponse.Error?.Message + " " + customResponse.Error?.Details);
            var customResult = JsonSerializer.Deserialize<ApplyOperationsResult>(
                customResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal(2, customResult.CreatedIds.Count);
            string customTextId = customResult.Operations[3].TextId!;
            string customAudioId = customResult.Operations[4].AudioId!;
            var customState = await StateAsync(client);
            var customRoot = customState.Timelines.Single(x => x.Id == "root");
            Assert.Equal("Invert()", customRoot.Main.Single(s => s.Id == "s1").CustomCode);
            Assert.Equal("Blur(1)", customRoot.Overlays.Single(o => o.Id == "o1").CustomCode);
            Assert.Equal("TextFx()", customRoot.Texts.Single(t => t.Id == customTextId).CustomCode);
            Assert.Equal("OldFx()", customRoot.Texts.Single(t => t.Id == "t1").CustomCode);
            Assert.Equal("AudioFx()", customRoot.Audio.Single(a => a.Id == customAudioId).CustomCode);
            var projectJson = (await client.SendRequestAsync(AutomationProtocol.Methods.GetProject)).Data!.Value;
            Assert.Equal("# start code", projectJson.GetProperty("customCodeStart").GetString());
            Assert.Equal("# end code", projectJson.GetProperty("customCodeEnd").GetString());
            var scriptText = JsonSerializer.Deserialize<GetScriptResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.GetScript)).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!.Text;
            Assert.Contains("# start code", scriptText);
            Assert.Contains("# end code", scriptText);
            Assert.Contains("Invert()", scriptText);
            Assert.Contains("TextFx()", scriptText);
            var groupScriptText = JsonSerializer.Deserialize<GetScriptResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.GetScript, new { timelineId = "g1" })).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!.Text;
            Assert.Contains("# start code", groupScriptText);
            Assert.DoesNotContain("# end code", groupScriptText);

            var createCustomResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("main.add_blank", ("as", "bx"), ("length", 2), ("customCode", "BlankFx()")),
                    Op("overlay.add_box", ("as", "ob"), ("start", 0), ("length", 2), ("width", 10), ("height", 10), ("customCode", "BoxFx()")),
                    Op("overlay.add_blur", ("as", "bl"), ("start", 0), ("length", 2), ("width", 10), ("height", 10), ("customCode", "BlurFx()")),
                    Op("main.add_group", ("as", "emp"), ("length", 3), ("customCode", "GroupFx()")),
                },
                label = "Custom code on creates",
            });
            Assert.True(createCustomResponse.Ok, createCustomResponse.Error?.Message + " " + createCustomResponse.Error?.Details);
            var createCustom = JsonSerializer.Deserialize<ApplyOperationsResult>(
                createCustomResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            string customBlankId = createCustom.Operations[0].SegmentId!;
            string customBoxId = createCustom.Operations[1].OverlayId!;
            string customBlurId = createCustom.Operations[2].OverlayId!;
            string emptyGroupClipId = createCustom.Operations[3].SegmentId!;
            Assert.StartsWith("g", createCustom.Operations[3].GroupId);
            var createdCustomState = await StateAsync(client);
            var createdCustomRoot = createdCustomState.Timelines.Single(x => x.Id == "root");
            Assert.Equal("BlankFx()", createdCustomRoot.Main.Single(s => s.Id == customBlankId).CustomCode);
            Assert.Equal("BoxFx()", createdCustomRoot.Overlays.Single(o => o.Id == customBoxId).CustomCode);
            Assert.Equal("BlurFx()", createdCustomRoot.Overlays.Single(o => o.Id == customBlurId).CustomCode);
            Assert.Equal("GroupFx()", createdCustomRoot.Main.Single(s => s.Id == emptyGroupClipId).CustomCode);
            var createdScript = JsonSerializer.Deserialize<GetScriptResult>(
                (await client.SendRequestAsync(AutomationProtocol.Methods.GetScript)).Data!.Value.GetRawText(),
                AutomationProtocol.Json)!.Text;
            Assert.Contains("BlankFx()", createdScript);
            Assert.Contains("BoxFx()", createdScript);
            Assert.Contains("BlurFx()", createdScript);

            var rejectedCode = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("project.update_custom_code", ("timelineId", "root"), ("start", "x")),
                },
            });
            Assert.False(rejectedCode.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, rejectedCode.Error!.Code);
            Assert.Equal("invalidParams", rejectedCode.Error.Details!.Value.GetProperty("reason").GetString());
            var aliasBatchTimeline = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                timelineId = "$g1",
                operations = new object[] { Op("main.add_blank", ("length", 1)) },
            });
            Assert.False(aliasBatchTimeline.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, aliasBatchTimeline.Error!.Code);
            var aliasOperationTimeline = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("main.add_blank", ("timelineId", "$g1"), ("length", 1)) },
            });
            Assert.False(aliasOperationTimeline.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, aliasOperationTimeline.Error!.Code);
            Assert.Equal("invalidParams", aliasOperationTimeline.Error.Details!.Value.GetProperty("reason").GetString());
            var missingText = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("text.delete", ("textId", "nope")) },
            });
            Assert.False(missingText.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, missingText.Error!.Code);
            Assert.Equal("invalidParams", missingText.Error.Details!.Value.GetProperty("reason").GetString());
            var staticEasing = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.set_position", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 5), ("x", 1), ("y", 2), ("easing", "linear")),
                },
            });
            Assert.False(staticEasing.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, staticEasing.Error!.Code);
            Assert.Equal("invalidParams", staticEasing.Error.Details!.Value.GetProperty("reason").GetString());
            var emptyCode = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[] { Op("project.update_custom_code") },
            });
            Assert.False(emptyCode.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, emptyCode.Error!.Code);

            var clearCode = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("project.update_custom_code", ("start", null), ("end", null)),
                    Op("main.update_segment", ("segmentId", "s1"),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = null })),
                    Op("overlay.update", ("overlayId", "o1"),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = null })),
                    Op("text.update", ("textId", customTextId),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = null })),
                    Op("text.update", ("textId", "t1"),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = null })),
                    Op("audio.update", ("audioId", customAudioId),
                        ("patch", new Dictionary<string, object?> { ["customCode"] = null })),
                },
                label = "Clear custom code",
            });
            Assert.True(clearCode.Ok, clearCode.Error?.Message + " " + clearCode.Error?.Details);
            var clearedState = await StateAsync(client);
            var clearedRoot = clearedState.Timelines.Single(x => x.Id == "root");
            Assert.Null(clearedRoot.Main.Single(s => s.Id == "s1").CustomCode);
            Assert.Null(clearedRoot.Overlays.Single(o => o.Id == "o1").CustomCode);
            Assert.Null(clearedRoot.Texts.Single(t => t.Id == customTextId).CustomCode);
            Assert.Null(clearedRoot.Texts.Single(t => t.Id == "t1").CustomCode);
            Assert.Null(clearedRoot.Audio.Single(a => a.Id == customAudioId).CustomCode);
            var clearedProject = (await client.SendRequestAsync(AutomationProtocol.Methods.GetProject)).Data!.Value;
            Assert.Equal("", clearedProject.GetProperty("customCodeStart").GetString());
            Assert.Equal("", clearedProject.GetProperty("customCodeEnd").GetString());

            var motionResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.set_position", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 0), ("x", 10), ("y", 20)),
                    Op("motion.enable", ("itemKind", "overlay"), ("itemId", "o1")),
                    Op("motion.set_position", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 10), ("x", 100), ("y", 60), ("easing", "smooth")),
                    Op("motion.add_keyframe", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 12)),
                    Op("motion.set_easing", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 5), ("easing", "easeIn")),
                    Op("motion.delete_keyframe", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 12)),
                },
                label = "Animate overlay",
            });
            Assert.True(motionResponse.Ok, motionResponse.Error?.Message + " " + motionResponse.Error?.Details);
            var motionState = await StateAsync(client);
            var animatedOverlay = motionState.Timelines.Single(x => x.Id == "root").Overlays.Single(o => o.Id == "o1");
            Assert.Equal((10, 20), (animatedOverlay.X, animatedOverlay.Y));
            Assert.Equal(2, animatedOverlay.Keyframes.Count);
            Assert.Equal((5, 10, 20, "easeIn"),
                (animatedOverlay.Keyframes[0].Frame, animatedOverlay.Keyframes[0].X, animatedOverlay.Keyframes[0].Y, animatedOverlay.Keyframes[0].Easing));
            Assert.Equal((10, 100, 60, "smooth"),
                (animatedOverlay.Keyframes[1].Frame, animatedOverlay.Keyframes[1].X, animatedOverlay.Keyframes[1].Y, animatedOverlay.Keyframes[1].Easing));
            var motionProject = (await client.SendRequestAsync(AutomationProtocol.Methods.GetProject)).Data!.Value;
            var rawOverlayKeys = motionProject.GetProperty("timeline").GetProperty("overlays")
                .EnumerateArray().Single(o => o.GetProperty("id").GetString() == "o1")
                .GetProperty("keyframes");
            Assert.Equal(0, rawOverlayKeys[0].GetProperty("frame").GetInt32());
            Assert.Equal(5, rawOverlayKeys[1].GetProperty("frame").GetInt32());

            var replaceKeys = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.set_keyframes", ("itemKind", "overlay"), ("itemId", "o1"), ("keyframes", new object[]
                    {
                        new { frame = 14, x = 20, y = 30, easing = "easeIn" },
                        new { frame = 5, x = 1, y = 2 },
                        new { frame = 10, x = 9, y = 8 },
                        new { frame = 10, x = 99, y = 88, easing = "easeOut" },
                    })),
                },
            });
            Assert.True(replaceKeys.Ok, replaceKeys.Error?.Message + " " + replaceKeys.Error?.Details);
            var replacedOverlay = (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Overlays.Single(o => o.Id == "o1");
            Assert.Equal(3, replacedOverlay.Keyframes.Count);
            Assert.Equal((5, 1, 2, "linear"),
                (replacedOverlay.Keyframes[0].Frame, replacedOverlay.Keyframes[0].X, replacedOverlay.Keyframes[0].Y, replacedOverlay.Keyframes[0].Easing));
            Assert.Equal((10, 99, 88, "easeOut"),
                (replacedOverlay.Keyframes[1].Frame, replacedOverlay.Keyframes[1].X, replacedOverlay.Keyframes[1].Y, replacedOverlay.Keyframes[1].Easing));
            Assert.Equal((14, 20, 30, "easeIn"),
                (replacedOverlay.Keyframes[2].Frame, replacedOverlay.Keyframes[2].X, replacedOverlay.Keyframes[2].Y, replacedOverlay.Keyframes[2].Easing));

            var removeResponse = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.remove", ("itemKind", "overlay"), ("itemId", "o1"), ("atFrame", 10)),
                },
            });
            Assert.True(removeResponse.Ok, removeResponse.Error?.Message + " " + removeResponse.Error?.Details);
            var staticOverlay = (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Overlays.Single(o => o.Id == "o1");
            Assert.Empty(staticOverlay.Keyframes);
            Assert.Equal((99, 88), (staticOverlay.X, staticOverlay.Y));

            var textMotion = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.enable", ("itemKind", "text"), ("itemId", "t1")),
                    Op("motion.set_position", ("itemKind", "text"), ("itemId", "t1"), ("frame", 3), ("x", 10), ("y", 20), ("easing", "easeOut")),
                    Op("text.add", ("as", "mt"), ("start", 0), ("length", 4), ("text", "Alias")),
                    Op("motion.enable", ("itemKind", "text"), ("itemId", "$mt")),
                    Op("motion.enable", ("timelineId", "g1"), ("itemKind", "text"), ("itemId", "t2")),
                },
                label = "Animate text",
            });
            Assert.True(textMotion.Ok, textMotion.Error?.Message + " " + textMotion.Error?.Details);
            var textMotionResult = JsonSerializer.Deserialize<ApplyOperationsResult>(
                textMotion.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            string motionTextId = textMotionResult.Operations[2].TextId!;
            var textState = await StateAsync(client);
            var textRoot = textState.Timelines.Single(x => x.Id == "root");
            var animatedText = textRoot.Texts.Single(t => t.Id == "t1");
            Assert.Equal((160.0, 178.0), (animatedText.X, animatedText.Y));
            Assert.Equal(2, animatedText.Keyframes.Count);
            Assert.Equal((1, 160, 178, "linear"),
                (animatedText.Keyframes[0].Frame, animatedText.Keyframes[0].X, animatedText.Keyframes[0].Y, animatedText.Keyframes[0].Easing));
            Assert.Equal((3, 10, 20, "easeOut"),
                (animatedText.Keyframes[1].Frame, animatedText.Keyframes[1].X, animatedText.Keyframes[1].Y, animatedText.Keyframes[1].Easing));
            var aliasText = textRoot.Texts.Single(t => t.Id == motionTextId);
            Assert.Single(aliasText.Keyframes);
            Assert.Equal(0, aliasText.Keyframes[0].Frame);
            var groupText = textState.Timelines.Single(x => x.Id == "g1").Texts.Single(t => t.Id == "t2");
            Assert.Equal(2, Assert.Single(groupText.Keyframes).Frame);

            var noEasingKey = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("text.add", ("as", "ek"), ("start", 0), ("length", 4), ("text", "Easing")),
                    Op("motion.set_keyframes", ("itemKind", "text"), ("itemId", "$ek"), ("keyframes", new object[]
                    {
                        new { frame = 2, x = 1, y = 2 },
                    })),
                    Op("motion.set_easing", ("itemKind", "text"), ("itemId", "$ek"), ("frame", 0), ("easing", "linear")),
                },
            });
            Assert.False(noEasingKey.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, noEasingKey.Error!.Code);
            Assert.Equal("invalidState", noEasingKey.Error.Details!.Value.GetProperty("reason").GetString());
            Assert.Contains("No keyframe exists at or before frame 0", noEasingKey.Error.Message);

            var addStatic = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.add_keyframe", ("itemKind", "overlay"), ("itemId", "o1"), ("frame", 5)),
                },
            });
            Assert.False(addStatic.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, addStatic.Error!.Code);
            Assert.Equal("invalidState", addStatic.Error.Details!.Value.GetProperty("reason").GetString());

            var outOfRange = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.set_position", ("itemKind", "text"), ("itemId", "t1"), ("frame", 99), ("x", 0), ("y", 0)),
                },
            });
            Assert.False(outOfRange.Ok);
            Assert.Contains("outside the item range", outOfRange.Error!.Message);

            var directKeys = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("text.add", ("as", "dk"), ("start", 0), ("length", 3), ("text", "Direct")),
                    Op("motion.set_keyframes", ("itemKind", "text"), ("itemId", "$dk"), ("keyframes", new object[]
                    {
                        new { frame = 1, x = 5, y = 6 },
                    })),
                },
                label = "Direct keyframes",
            });
            Assert.True(directKeys.Ok, directKeys.Error?.Message + " " + directKeys.Error?.Details);
            var directResult = JsonSerializer.Deserialize<ApplyOperationsResult>(
                directKeys.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            string directTextId = directResult.Operations[0].TextId!;
            var directText = (await StateAsync(client)).Timelines.Single(x => x.Id == "root").Texts.Single(t => t.Id == directTextId);
            Assert.Equal((160.0, 178.0), (directText.X, directText.Y));
            var directKey = Assert.Single(directText.Keyframes);
            Assert.Equal((1, 5, 6, "linear"), (directKey.Frame, directKey.X, directKey.Y, directKey.Easing));

            var clearKeys = await client.SendRequestAsync(AutomationProtocol.Methods.ApplyOperations, new
            {
                operations = new object[]
                {
                    Op("motion.set_keyframes", ("itemKind", "overlay"), ("itemId", "o1"), ("keyframes", Array.Empty<object>())),
                },
            });
            Assert.True(clearKeys.Ok, clearKeys.Error?.Message + " " + clearKeys.Error?.Details);
            Assert.Empty((await StateAsync(client)).Timelines.Single(x => x.Id == "root").Overlays.Single(o => o.Id == "o1").Keyframes);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void BridgeForwardsEditingAndProjectTools() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-bridge-edit");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            UseProject(window, SampleProject(), Path.Combine(_dir.FullName, "bridge-edit.avsproj"));
            Assert.True(window.StartAutomationServer(folder));
            var bridge = new BridgeSession(folder);
            object[] operations =
            [
                Op("main.add_blank", ("as", "b"), ("length", 12), ("color", "#223344")),
                Op("text.add", ("start", 1), ("length", 6), ("text", "Bridge")),
            ];
            var applied = await bridge.CallToolAsync("apply_operations",
                Args(("operations", operations), ("label", "Bridge edit")));
            Assert.NotEqual(true, applied.IsError);
            var appliedData = ParseEnvelope(applied).GetProperty("data");
            Assert.Equal(2, appliedData.GetProperty("createdIds").GetArrayLength());
            Assert.Equal("Bridge edit", appliedData.GetProperty("label").GetString());
            string blankId = appliedData.GetProperty("createdIds")[0].GetString()!;

            var selected = await bridge.CallToolAsync("select_items", Args(("items", new object[]
            {
                new { kind = "segment", id = blankId },
            })));
            Assert.NotEqual(true, selected.IsError);
            Assert.Equal(blankId, ParseEnvelope(selected).GetProperty("data").GetProperty("selection").GetProperty("id").GetString());

            var playhead = await bridge.CallToolAsync("set_playhead", Args(("frame", 7)));
            Assert.NotEqual(true, playhead.IsError);
            Assert.Equal(7, ParseEnvelope(playhead).GetProperty("data").GetProperty("playhead").GetProperty("frame").GetInt32());

            var openedGroup = await bridge.CallToolAsync("open_group", Args(("groupId", "g1")));
            Assert.NotEqual(true, openedGroup.IsError);
            var openedData = ParseEnvelope(openedGroup).GetProperty("data");
            Assert.Equal("g1", openedData.GetProperty("currentTimeline").GetString());
            Assert.Equal(["g1"], openedData.GetProperty("groupPath").EnumerateArray().Select(e => e.GetString()!).ToArray());
            var closedGroup = await bridge.CallToolAsync("close_group", Args(("all", true)));
            Assert.NotEqual(true, closedGroup.IsError);
            Assert.Equal("root", ParseEnvelope(closedGroup).GetProperty("data").GetProperty("currentTimeline").GetString());
            var badOpen = await bridge.CallToolAsync("open_group", Args(("groupId", "g1"), ("segmentId", "s3")));
            Assert.True(badOpen.IsError);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams,
                ParseEnvelope(badOpen).GetProperty("error").GetProperty("code").GetString());

            var undo = await bridge.CallToolAsync("undo", null);
            Assert.NotEqual(true, undo.IsError);
            var undoData = ParseEnvelope(undo).GetProperty("data");
            Assert.Equal("Bridge edit", undoData.GetProperty("label").GetString());
            Assert.True(undoData.GetProperty("undo").GetProperty("canRedo").GetBoolean());
            var redo = await bridge.CallToolAsync("redo", null);
            Assert.NotEqual(true, redo.IsError);
            Assert.Equal("Bridge edit", ParseEnvelope(redo).GetProperty("data").GetProperty("label").GetString());

            string savePath = Path.Combine(_dir.FullName, "bridge-saved.avsproj");
            var save = await bridge.CallToolAsync("project_save_as", Args(("path", savePath)));
            Assert.NotEqual(true, save.IsError);
            Assert.True(File.Exists(savePath));
            var saveAgain = await bridge.CallToolAsync("project_save_as", Args(("path", savePath)));
            Assert.True(saveAgain.IsError);
            Assert.Equal(AutomationProtocol.ErrorCodes.TargetExists,
                ParseEnvelope(saveAgain).GetProperty("error").GetProperty("code").GetString());

            var badArg = await bridge.CallToolAsync("apply_operations",
                Args(("operations", operations), ("bogus", 1)));
            Assert.True(badArg.IsError);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams,
                ParseEnvelope(badArg).GetProperty("error").GetProperty("code").GetString());
            var missingOps = await bridge.CallToolAsync("apply_operations", null);
            Assert.True(missingOps.IsError);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams,
                ParseEnvelope(missingOps).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void OptionsDialogLoadsWithAutomationCheckbox() => OnStaAsync(() =>
    {
        var dialog = new AvsSplice.App.Dialogs.OptionsDialog(new AppSettings { AutomationEnabled = false }, true);
        try
        {
            var box = (CheckBox)dialog.FindName("AutomationEnabledBox");
            Assert.NotNull(box);
            Assert.True(box.IsChecked);
            var save = (Button)dialog.FindName("SaveMcpConfigButton");
            Assert.NotNull(save);
            Assert.Equal(Visibility.Visible, save.Visibility);
            Assert.True(save.IsEnabled);
            box.IsChecked = false;
            Assert.Equal(Visibility.Visible, save.Visibility);
            Assert.False(save.IsEnabled);
            box.IsChecked = true;
            Assert.True(save.IsEnabled);
        }
        finally
        {
            try { dialog.Close(); } catch { /* never shown */ }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void OptionsDialogBuildsMcpConfigJson()
    {
        const string exe = @"C:\Program Files\AvsSplice\AvsSplice.Mcp.exe";
        using var doc = System.Text.Json.JsonDocument.Parse(
            AvsSplice.App.Dialogs.OptionsDialog.BuildMcpConfigJson(exe));
        var command = doc.RootElement.GetProperty("mcpServers").GetProperty("avssplice").GetProperty("command").GetString();
        Assert.Equal(exe, command);
        Assert.Contains("\\", doc.RootElement.GetProperty("mcpServers").GetProperty("avssplice")
            .GetProperty("command").GetRawText());
    }

    [Fact]
    public void BridgeForwardsStateScriptsAndImages() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            string projectPath = Path.Combine(_dir.FullName, "sample.avsproj");
            UseProject(window, SampleProject(), projectPath);
            Assert.True(window.StartAutomationServer(folder));
            var bridge = new BridgeSession(folder);

            var listed = await bridge.CallToolAsync("list_instances", null);
            Assert.NotEqual(true, listed.IsError);
            var listJson = ParseEnvelope(listed);
            Assert.True(listJson.GetProperty("ok").GetBoolean());
            var instance = Assert.Single(listJson.GetProperty("data").GetProperty("instances").EnumerateArray());
            string instanceId = instance.GetProperty("instanceId").GetString()!;
            Assert.True(instance.GetProperty("default").GetBoolean());
            Assert.Equal("sample", instance.GetProperty("projectTitle").GetString());
            Assert.False(instance.TryGetProperty("token", out _));

            var selected = await bridge.CallToolAsync("select_instance", Args(("instanceId", instanceId)));
            Assert.NotEqual(true, selected.IsError);
            Assert.Equal(instanceId, bridge.SelectedInstanceId);
            var selectedEnvelope = ParseEnvelope(selected);
            Assert.Equal(instanceId, selectedEnvelope.GetProperty("data").GetProperty("defaultInstanceId").GetString());
            Assert.True(selectedEnvelope.GetProperty("data").GetProperty("instance").GetProperty("default").GetBoolean());

            var state = await bridge.CallToolAsync("get_state", Args(("include", new[] { "view", "revisions" })));
            Assert.NotEqual(true, state.IsError);
            Assert.False(ParseEnvelope(state).GetProperty("data").GetProperty("view").GetProperty("simpleMode").GetBoolean());

            var validate = await bridge.CallToolAsync("validate_script", Args(("timelineId", "g1")));
            Assert.NotEqual(true, validate.IsError);
            Assert.Equal(10, ParseEnvelope(validate).GetProperty("data").GetProperty("frameCount").GetInt32());
            var rejectedScope = await bridge.CallToolAsync("validate_script", Args(("scope", "g1")));
            Assert.True(rejectedScope.IsError);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams,
                ParseEnvelope(rejectedScope).GetProperty("error").GetProperty("code").GetString());

            var script = await bridge.CallToolAsync("get_script", Args(("limit", 3)));
            Assert.NotEqual(true, script.IsError);
            Assert.Equal(3, ParseEnvelope(script).GetProperty("data").GetProperty("text").GetString()!.Split('\n').Length);

            var capture = await bridge.CallToolAsync("capture_frame", Args(
                ("frame", 4), ("maxWidth", 160), ("includeImage", true)));
            Assert.NotEqual(true, capture.IsError);
            var captureEnvelope = ParseEnvelope(capture);
            Assert.True(captureEnvelope.GetProperty("ok").GetBoolean());
            var imageBlock = Assert.Single(capture.Content.OfType<ImageContentBlock>());
            Assert.Equal("image/png", imageBlock.MimeType);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, imageBlock.DecodedData.Span[..4].ToArray());
            string capturePath = captureEnvelope.GetProperty("data").GetProperty("path").GetString()!;
            try { File.Delete(capturePath); } catch { /* ignore */ }

            var noImage = await bridge.CallToolAsync("capture_frame", Args(
                ("frame", 4), ("maxWidth", 80), ("includeImage", false)));
            Assert.NotEqual(true, noImage.IsError);
            Assert.DoesNotContain(noImage.Content, c => c is ImageContentBlock);
            string noImagePath = ParseEnvelope(noImage).GetProperty("data").GetProperty("path").GetString()!;
            try { File.Delete(noImagePath); } catch { /* ignore */ }

            var badArg = await bridge.CallToolAsync("get_state", Args(("bogus", 1)));
            Assert.True(badArg.IsError);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams,
                ParseEnvelope(badArg).GetProperty("error").GetProperty("code").GetString());

            var missing = await bridge.CallToolAsync("select_instance", Args(("instanceId", "does-not-exist")));
            Assert.True(missing.IsError);
            Assert.Equal("instanceNotFound",
                ParseEnvelope(missing).GetProperty("error").GetProperty("code").GetString());

            window.StopAutomationServer();
            var afterClose = await bridge.CallToolAsync("get_state", null);
            Assert.True(afterClose.IsError);
            Assert.Equal("noInstances",
                ParseEnvelope(afterClose).GetProperty("error").GetProperty("code").GetString());
            Assert.Null(bridge.SelectedInstanceId);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void BridgeCaptureMaxWidthDefaultsByIncludeImage() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-width");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            var project = SampleProject();
            project.Settings.Width = 1400;
            project.Settings.Height = 200;
            UseProject(window, project, Path.Combine(_dir.FullName, "wide.avsproj"));
            Assert.True(window.StartAutomationServer(folder));
            var bridge = new BridgeSession(folder);

            var withImage = await bridge.CallToolAsync("capture_frame", Args(("frame", 0)));
            Assert.NotEqual(true, withImage.IsError);
            var withImageData = ParseEnvelope(withImage).GetProperty("data");
            Assert.Equal(1280, withImageData.GetProperty("width").GetInt32());
            Assert.Equal(1400, withImageData.GetProperty("sourceWidth").GetInt32());
            Assert.Single(withImage.Content.OfType<ImageContentBlock>());
            string withImagePath = withImageData.GetProperty("path").GetString()!;
            try { File.Delete(withImagePath); } catch { /* ignore */ }

            var noImage = await bridge.CallToolAsync("capture_frame", Args(("frame", 0), ("includeImage", false)));
            Assert.NotEqual(true, noImage.IsError);
            var noImageData = ParseEnvelope(noImage).GetProperty("data");
            Assert.Equal(1400, noImageData.GetProperty("width").GetInt32());
            Assert.Equal(1400, noImageData.GetProperty("sourceWidth").GetInt32());
            Assert.DoesNotContain(noImage.Content, c => c is ImageContentBlock);
            string noImagePath = noImageData.GetProperty("path").GetString()!;
            try { File.Delete(noImagePath); } catch { /* ignore */ }
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void BridgeResolvesAmbiguousInstancesWithPerCallOverride() => OnStaAsync(async () =>
    {
        var previousTools = Tools.Settings;
        var first = new MainWindow();
        var second = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-two");
        try
        {
            SettingsOf(first).SimpleMode = false;
            SettingsOf(second).SimpleMode = false;
            SettingsOf(first).AutosaveSeconds = 0;
            SettingsOf(second).AutosaveSeconds = 0;
            UseProject(first, SampleProject(), Path.Combine(_dir.FullName, "one.avsproj"));
            UseProject(second, SampleProject(), Path.Combine(_dir.FullName, "two.avsproj"));
            Assert.True(first.StartAutomationServer(folder));
            Assert.True(second.StartAutomationServer(folder));
            var bridge = new BridgeSession(folder);

            var listed = ParseEnvelope(await bridge.CallToolAsync("list_instances", null));
            var instances = listed.GetProperty("data").GetProperty("instances").EnumerateArray().ToList();
            Assert.Equal(2, instances.Count);
            Assert.All(instances, i => Assert.False(i.GetProperty("default").GetBoolean()));
            Assert.Equal(JsonValueKind.Null, listed.GetProperty("data").GetProperty("defaultInstanceId").ValueKind);

            var ambiguous = await bridge.CallToolAsync("get_state", null);
            Assert.True(ambiguous.IsError);
            var ambiguousEnv = ParseEnvelope(ambiguous);
            Assert.Equal("ambiguousInstance", ambiguousEnv.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(2, ambiguousEnv.GetProperty("error").GetProperty("details").GetProperty("instances").GetArrayLength());

            string firstId = AutomationDiscoveryStore.ReadAll(folder).Single(i => i.Info.ProjectTitle == "one").Info.InstanceId;
            string secondId = AutomationDiscoveryStore.ReadAll(folder).Single(i => i.Info.ProjectTitle == "two").Info.InstanceId;

            var targeted = await bridge.CallToolAsync("get_state", Args(("instanceId", firstId), ("include", new[] { "project" })));
            Assert.NotEqual(true, targeted.IsError);
            Assert.Equal("one", ParseEnvelope(targeted).GetProperty("data").GetProperty("project").GetProperty("title").GetString());

            Assert.NotEqual(true, (await bridge.CallToolAsync("select_instance", Args(("instanceId", secondId)))).IsError);
            var sticky = await bridge.CallToolAsync("get_state", Args(("include", new[] { "project" })));
            Assert.Equal("two", ParseEnvelope(sticky).GetProperty("data").GetProperty("project").GetProperty("title").GetString());

            var overrideSticky = await bridge.CallToolAsync("get_state",
                Args(("instanceId", firstId), ("include", new[] { "project" })));
            Assert.Equal("one", ParseEnvelope(overrideSticky).GetProperty("data").GetProperty("project").GetProperty("title").GetString());

            var unknownWithSticky = await bridge.CallToolAsync("select_instance", Args(("instanceId", "does-not-exist")));
            Assert.True(unknownWithSticky.IsError);
            var errorInstances = ParseEnvelope(unknownWithSticky).GetProperty("error").GetProperty("details")
                .GetProperty("instances").EnumerateArray().ToList();
            Assert.True(errorInstances.Single(i => i.GetProperty("instanceId").GetString() == secondId)
                .GetProperty("default").GetBoolean());
            Assert.False(errorInstances.Single(i => i.GetProperty("instanceId").GetString() == firstId)
                .GetProperty("default").GetBoolean());
        }
        finally
        {
            Cleanup(first);
            Cleanup(second);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void McpBridgeAnalyzeBeatsAndAudioEnvelopeCoverMediaItemAndTimelineMix() => OnStaAsync(async () =>
    {
        if (string.IsNullOrEmpty(Tools.Ffmpeg) || !File.Exists(Tools.Ffmpeg)) return;

        string wavPath = Path.Combine(_dir.FullName, "beat120.wav");
        WriteBeatWav(wavPath, bpm: 120.0, durationSeconds: 6.0);

        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-audio");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;

            var project = new Project();
            project.Settings.Fps = new Rational(30, 1);
            project.Settings.SourceLoader = Tools.DefaultSourceLoader(Tools.Ffms2 != null, Tools.Lsmash != null);
            var audioMedia = new MediaItem
            {
                Id = "m1",
                Path = wavPath,
                Kind = MediaKind.Audio,
                Info = new MediaInfo { HasAudio = true, DurationSeconds = 6.0, AudioRate = 44100, AudioChannels = 1 },
            };
            project.Media.Add(audioMedia);
            // 6 seconds (180 frames) of blank video on main track.
            project.Timeline.Main.Add(new Segment { Id = "s1", BlankColor = 0x101010, In = 0, Out = 179 });
            // Audio clip starts at timeline frame 60 (2 s), uses source frames [15..134] (4 s -> timeline frames 60..179).
            project.Timeline.Audio.Add(new AudioClip
            {
                Id = "a1",
                MediaId = "m1",
                Start = 60,
                In = 15,
                Out = 134,
                Lane = 0,
                Volume = 1.0,
            });
            project.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "Beat", Start = 60, Length = 30 });

            UseProject(window, project, Path.Combine(_dir.FullName, "beats.avsproj"));
            Assert.True(window.StartAutomationServer(folder));
            var bridge = new BridgeSession(folder);

            // 1. Analyze media bin item directly.
            var mediaBeats = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"),
                ("includeOnsets", true),
                ("onsetBand", "low"),
                ("includeSections", true))));
            Assert.True(mediaBeats.GetProperty("ok").GetBoolean());
            var mediaData = mediaBeats.GetProperty("data");
            Assert.Equal("media", mediaData.GetProperty("target").GetProperty("kind").GetString());
            Assert.True(mediaData.GetProperty("hasSignal").GetBoolean());
            Assert.InRange(mediaData.GetProperty("bpm").GetDouble(), 117.0, 123.0);
            Assert.True(mediaData.GetProperty("beats").GetArrayLength() >= 10);
            Assert.True(mediaData.GetProperty("onsets").GetArrayLength() >= 8);
            Assert.True(mediaData.GetProperty("sections").GetArrayLength() >= 1);

            // 1b. downbeatsOnly returns only bar downbeats, renumbered from 0.
            var downbeatRes = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"), ("downbeatsOnly", true))));
            Assert.True(downbeatRes.GetProperty("ok").GetBoolean());
            var downbeatList = downbeatRes.GetProperty("data").GetProperty("beats").EnumerateArray().ToList();
            Assert.NotEmpty(downbeatList);
            Assert.True(downbeatList.Count < mediaData.GetProperty("beats").GetArrayLength());
            Assert.All(downbeatList, b => Assert.True(b.GetProperty("isDownbeat").GetBoolean()));
            Assert.All(downbeatList, b => Assert.True(b.GetProperty("bar").GetInt32() >= 1));
            Assert.Equal(downbeatList.Select(b => b.GetProperty("index").GetInt32()),
                Enumerable.Range(0, downbeatList.Count));

            // 1c. outputPath writes full JSON and returns a compact summary.
            string nestedJson = Path.Combine(_dir.FullName, "nested", "out", "beats-full.json");
            var savedRes = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"),
                ("downbeatsOnly", true),
                ("includeOnsets", true),
                ("includeSections", true),
                ("outputPath", nestedJson))));
            Assert.True(savedRes.GetProperty("ok").GetBoolean());
            var savedData = savedRes.GetProperty("data");
            Assert.Equal(nestedJson, savedData.GetProperty("outputPath").GetString());
            Assert.True(File.Exists(nestedJson));
            Assert.Equal(new FileInfo(nestedJson).Length, savedData.GetProperty("bytes").GetInt64());
            Assert.False(savedData.TryGetProperty("beats", out _));
            var keys = savedData.GetProperty("keys").EnumerateArray().Select(k => k.GetString()).ToList();
            Assert.Contains("beats", keys);
            Assert.Contains("onsets", keys);
            Assert.Contains("sections", keys);
            Assert.Contains("target", keys);
            using (var savedDoc = JsonDocument.Parse(File.ReadAllText(nestedJson)))
            {
                var savedRoot = savedDoc.RootElement;
                var savedBeats = savedRoot.GetProperty("beats").EnumerateArray().ToList();
                Assert.Equal(savedBeats.Count, savedData.GetProperty("counts").GetProperty("beats").GetInt32());
                Assert.Equal(savedBeats.Count, savedData.GetProperty("counts").GetProperty("downbeats").GetInt32());
                Assert.Equal(savedRoot.GetProperty("onsets").GetArrayLength(),
                    savedData.GetProperty("counts").GetProperty("onsets").GetInt32());
                Assert.Equal(savedRoot.GetProperty("sections").GetArrayLength(),
                    savedData.GetProperty("counts").GetProperty("sections").GetInt32());
                Assert.InRange(savedRoot.GetProperty("bpm").GetDouble(), 117.0, 123.0);
            }

            // Existing target fails unless overwrite:true; relative path resolves against the project folder.
            var existsRes = await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"), ("outputPath", Path.Combine("nested", "out", "beats-full.json"))));
            Assert.True(existsRes.IsError);
            Assert.Equal("targetExists", ParseEnvelope(existsRes).GetProperty("error").GetProperty("code").GetString());
            var relSaved = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"), ("outputPath", "rel-beats.json"))));
            Assert.True(relSaved.GetProperty("ok").GetBoolean(), relSaved.ToString());
            Assert.Equal(Path.Combine(_dir.FullName, "rel-beats.json"),
                relSaved.GetProperty("data").GetProperty("outputPath").GetString());
            var overwriteRes = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"), ("outputPath", nestedJson), ("overwrite", true))));
            Assert.True(overwriteRes.GetProperty("ok").GetBoolean());
            var dirRes = await bridge.CallToolAsync("analyze_beats", Args(
                ("mediaId", "m1"), ("outputPath", _dir.FullName)));
            Assert.True(dirRes.IsError);
            Assert.Equal("invalidParams", ParseEnvelope(dirRes).GetProperty("error").GetProperty("code").GetString());

            // 2. Analyze specific AudioClip on timeline -> beats mapped into timeline frames [60..179].
            var clipBeats = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                ("timelineId", "root"),
                ("itemId", "a1"))));
            Assert.True(clipBeats.GetProperty("ok").GetBoolean());
            var clipData = clipBeats.GetProperty("data");
            Assert.Equal("audio", clipData.GetProperty("target").GetProperty("kind").GetString());
            Assert.Equal("a1", clipData.GetProperty("target").GetProperty("itemId").GetString());
            Assert.Equal(60, clipData.GetProperty("rangeStartFrame").GetInt32());
            Assert.Equal(179, clipData.GetProperty("rangeEndFrame").GetInt32());
            var clipBeatFrames = clipData.GetProperty("beats").EnumerateArray()
                .Select(b => b.GetProperty("frame").GetInt32()).ToList();
            Assert.True(clipBeatFrames.Count >= 6);
            Assert.All(clipBeatFrames, f => Assert.InRange(f, 60, 179));

            // 3. Envelope on media item and on audio clip.
            var envRes = ParseEnvelope(await bridge.CallToolAsync("get_audio_envelope", Args(
                ("mediaId", "m1"),
                ("startFrame", 0),
                ("endFrame", 89),
                ("maxBuckets", 30))));
            Assert.True(envRes.GetProperty("ok").GetBoolean());
            var envData = envRes.GetProperty("data");
            Assert.True(envData.GetProperty("hasSignal").GetBoolean());
            Assert.True(envData.GetProperty("buckets").GetArrayLength() <= 30);
            Assert.True(envData.GetProperty("overallPeak").GetDouble() > 0.3);

            // 4. Whole-timeline mix envelope & beats (only if AviSynth + source plugin are available for ffmpeg -f avisynth).
            if (StartupRequirements.AvisynthAvailable() && (Tools.Ffms2 ?? Tools.Lsmash) != null)
            {
                var mixEnv = ParseEnvelope(await bridge.CallToolAsync("get_audio_envelope", Args(
                    ("timelineId", "root"),
                    ("maxBuckets", 60),
                    ("silenceThresholdDb", -40.0),
                    ("minSilenceSeconds", 0.5))));
                Assert.True(mixEnv.GetProperty("ok").GetBoolean());
                var mixEnvData = mixEnv.GetProperty("data");
                Assert.Equal("timeline", mixEnvData.GetProperty("target").GetProperty("kind").GetString());
                Assert.True(mixEnvData.GetProperty("hasSignal").GetBoolean());
                // Leading 60 frames (2 s) before the audio clip starts at frame 60 must be detected as silence.
                var silences = mixEnvData.GetProperty("silences").EnumerateArray().ToList();
                Assert.Contains(silences, s => s.GetProperty("startFrame").GetInt32() <= 2 && s.GetProperty("endFrame").GetInt32() >= 55);

                var mixBeats = ParseEnvelope(await bridge.CallToolAsync("analyze_beats", Args(
                    ("timelineId", "root"))));
                Assert.True(mixBeats.GetProperty("ok").GetBoolean());
                Assert.InRange(mixBeats.GetProperty("data").GetProperty("bpm").GetDouble(), 116.0, 124.0);
            }

            // 5. Validation & error cases.
            var conflict = await bridge.CallToolAsync("analyze_beats", Args(("mediaId", "m1"), ("timelineId", "root")));
            Assert.True(conflict.IsError);
            Assert.Equal("invalidParams", ParseEnvelope(conflict).GetProperty("error").GetProperty("code").GetString());

            var missingMedia = await bridge.CallToolAsync("analyze_beats", Args(("mediaId", "m999")));
            Assert.True(missingMedia.IsError);
            Assert.Equal("itemNotFound", ParseEnvelope(missingMedia).GetProperty("error").GetProperty("code").GetString());

            var missingTimeline = await bridge.CallToolAsync("analyze_beats", Args(("timelineId", "g999")));
            Assert.True(missingTimeline.IsError);
            Assert.Equal("timelineNotFound", ParseEnvelope(missingTimeline).GetProperty("error").GetProperty("code").GetString());

            var missingItem = await bridge.CallToolAsync("analyze_beats", Args(("timelineId", "root"), ("itemId", "a999")));
            Assert.True(missingItem.IsError);
            Assert.Equal("itemNotFound", ParseEnvelope(missingItem).GetProperty("error").GetProperty("code").GetString());

            var textItem = await bridge.CallToolAsync("analyze_beats", Args(("timelineId", "root"), ("itemId", "t1")));
            Assert.True(textItem.IsError);
            Assert.Equal("invalidParams", ParseEnvelope(textItem).GetProperty("error").GetProperty("code").GetString());

            var badRange = await bridge.CallToolAsync("get_audio_envelope", Args(("mediaId", "m1"), ("startFrame", 50), ("endFrame", 10)));
            Assert.True(badRange.IsError);
            Assert.Equal("invalidParams", ParseEnvelope(badRange).GetProperty("error").GetProperty("code").GetString());

            var badBpm = await bridge.CallToolAsync("analyze_beats", Args(("mediaId", "m1"), ("minBpm", 150), ("maxBpm", 100)));
            Assert.True(badBpm.IsError);
            Assert.Equal("invalidParams", ParseEnvelope(badBpm).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            Cleanup(window);
        }
    });

    [Fact]
    public void McpBridgeSplitBySceneBlocksAndSplitsTrimmedClip() => OnStaAsync(async () =>
    {
        string? ffmpeg = TestSourceTools.Ffmpeg();
        if (string.IsNullOrEmpty(ffmpeg)) return;
        string video = Path.Combine(_dir.FullName, "scenes.avi");
        if (!WriteSceneVideo(ffmpeg, video)) return;

        var previousTools = Tools.Settings;
        var window = new MainWindow();
        string folder = Path.Combine(_dir.FullName, "instances-scene");
        try
        {
            SettingsOf(window).SimpleMode = false;
            SettingsOf(window).AutosaveSeconds = 0;
            SettingsOf(window).FfmpegPath = ffmpeg;
            var fps = new Rational(10, 1);
            var project = new Project
            {
                Settings = new ProjectSettings
                {
                    Width = 64,
                    Height = 64,
                    Fps = fps,
                    PixelType = PixelType.YV12,
                    SourceLoader = SourceLoader.FFMS2,
                },
            };
            project.Media.Add(new MediaItem
            {
                Id = "m1",
                Path = video,
                Kind = MediaKind.Video,
                FrameCount = 60,
                FrameCountFps = fps,
                Info = new MediaInfo
                {
                    HasVideo = true,
                    DurationSeconds = 6.0,
                    Width = 64,
                    Height = 64,
                    Fps = fps,
                },
            });
            // Trimmed clip 1.0..4.9 s; source cuts at 2.0 s (frame 20) and 4.0 s (frame 40).
            project.Timeline.Main.Add(new Segment { Id = "clip", MediaId = "m1", In = 10, Out = 49 });
            UseProject(window, project, Path.Combine(_dir.FullName, "scene.avsproj"));
            Assert.True(window.StartAutomationServer(folder));
            var bridge = new BridgeSession(folder);

            var before = ParseEnvelope(await bridge.CallToolAsync("get_state", Args(
                ("include", new[] { "revisions", "timelines" }))));
            long initialRev = before.GetProperty("data").GetProperty("revisions")
                .GetProperty("projectRevision").GetInt64();

            var badThreshold = ParseEnvelope(await bridge.CallToolAsync("apply_operations", Args(
                ("operations", new[] { Op("main.split_by_scene", ("segmentId", "clip"), ("threshold", 1.0)) }))));
            Assert.False(badThreshold.GetProperty("ok").GetBoolean());
            Assert.Equal("operationFailed", badThreshold.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal("invalidParams", badThreshold.GetProperty("error").GetProperty("details")
                .GetProperty("reason").GetString());

            var dry = ParseEnvelope(await bridge.CallToolAsync("apply_operations", Args(
                ("operations", new[] { Op("main.split_by_scene", ("segmentId", "clip"), ("threshold", 0.3)) }),
                ("dryRun", true))));
            Assert.True(dry.GetProperty("ok").GetBoolean(), dry.ToString());
            var dryData = dry.GetProperty("data");
            Assert.True(dryData.GetProperty("dryRun").GetBoolean());
            Assert.Equal(2, dryData.GetProperty("createdIds").GetArrayLength());
            Assert.Equal(3, dryData.GetProperty("operations")[0].GetProperty("splitSegmentIds").GetArrayLength());
            var afterDry = ParseEnvelope(await bridge.CallToolAsync("get_state", Args(
                ("include", new[] { "revisions", "timelines" }))));
            Assert.Equal(initialRev, afterDry.GetProperty("data").GetProperty("revisions")
                .GetProperty("projectRevision").GetInt64());
            Assert.Equal(1, RootMain(afterDry).GetArrayLength());

            var wet = ParseEnvelope(await bridge.CallToolAsync("apply_operations", Args(
                ("operations", new[] { Op("main.split_by_scene", ("segmentId", "clip"), ("threshold", 0.3)) }),
                ("label", "Split by scene"))));
            Assert.True(wet.GetProperty("ok").GetBoolean(), wet.ToString());
            var wetData = wet.GetProperty("data");
            Assert.Equal("Split by scene", wetData.GetProperty("label").GetString());
            var op = wetData.GetProperty("operations")[0];
            Assert.Equal("main.split_by_scene", op.GetProperty("op").GetString());
            Assert.Equal("clip", op.GetProperty("segmentId").GetString());
            var splitIds = op.GetProperty("splitSegmentIds").EnumerateArray().Select(x => x.GetString()).ToList();
            Assert.Equal(3, splitIds.Count);
            Assert.Equal("clip", splitIds[0]);
            Assert.Equal(3, splitIds.Distinct().Count());
            Assert.Equal(splitIds.Skip(1), wetData.GetProperty("createdIds").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(0, op.GetProperty("warnings").GetArrayLength());

            var afterWet = ParseEnvelope(await bridge.CallToolAsync("get_state", Args(
                ("include", new[] { "undo", "timelines" }))));
            var main = RootMain(afterWet);
            Assert.Equal(3, main.GetArrayLength());
            for (int i = 0; i < splitIds.Count; i++) Assert.Equal(splitIds[i], main[i].GetProperty("id").GetString());
            Assert.Equal((10, 19), (main[0].GetProperty("in").GetInt32(), main[0].GetProperty("out").GetInt32()));
            Assert.Equal((20, 39), (main[1].GetProperty("in").GetInt32(), main[1].GetProperty("out").GetInt32()));
            Assert.Equal((40, 49), (main[2].GetProperty("in").GetInt32(), main[2].GetProperty("out").GetInt32()));
            Assert.Equal("Split by scene", afterWet.GetProperty("data").GetProperty("undo")
                .GetProperty("undoLabel").GetString());
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    private static JsonElement RootMain(JsonElement stateEnvelope) =>
        stateEnvelope.GetProperty("data").GetProperty("timelines").EnumerateArray()
            .Single(t => t.GetProperty("id").GetString() == "root").GetProperty("main");

    private static bool WriteSceneVideo(string ffmpeg, string path)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "64x64", "-r", "10", "-i", "-",
            "-c:v", "mjpeg", "-q:v", "2", path,
        }) psi.ArgumentList.Add(arg);
        using var make = Process.Start(psi)!;
        byte[] frame = new byte[64 * 64 * 3];
        for (int f = 0; f < 60; f++)
        {
            byte r = f < 20 ? (byte)255 : (byte)0;
            byte g = f >= 40 ? (byte)255 : (byte)0;
            byte b = f >= 20 && f < 40 ? (byte)255 : (byte)0;
            for (int i = 0; i < frame.Length; i += 3)
            {
                frame[i] = r;
                frame[i + 1] = g;
                frame[i + 2] = b;
            }
            make.StandardInput.BaseStream.Write(frame);
        }
        make.StandardInput.Close();
        make.WaitForExit();
        return make.ExitCode == 0;
    }

    private static void WriteBeatWav(string path, double bpm, double durationSeconds)
    {
        const int sampleRate = 44100;
        int totalSamples = (int)Math.Round(durationSeconds * sampleRate);
        var pcm = new short[totalSamples];
        double period = 60.0 / bpm;
        for (double t = 0.0; t < durationSeconds - 0.05; t += period)
        {
            int start = (int)Math.Round(t * sampleRate);
            int len = Math.Min((int)(0.09 * sampleRate), totalSamples - start);
            for (int i = 0; i < len; i++)
            {
                double dt = (double)i / sampleRate;
                double env = Math.Exp(-dt * 32.0);
                double freq = 55.0 + 90.0 * Math.Exp(-dt * 35.0);
                double s = 0.85 * env * Math.Sin(2.0 * Math.PI * freq * dt);
                if (i < 200) s += 0.35 * (1.0 - i / 200.0) * Math.Sin(2.0 * Math.PI * 1800.0 * dt);
                pcm[start + i] = (short)Math.Clamp((int)Math.Round(s * 32767.0), short.MinValue, short.MaxValue);
            }
        }
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        int dataBytes = pcm.Length * 2;
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (short sample in pcm) bw.Write(sample);
    }

    private static (string Id, int Start, int End, int Length, int BlankColor) SegmentTuple(SegmentState s) =>
        (s.Id, s.Start, s.End, s.Length, Convert.ToInt32(s.BlankColor!.TrimStart('#'), 16));

    private static (string Id, int Start, int End, int Length, string? GroupId) SegmentGroupTuple(SegmentState s) =>
        (s.Id, s.Start, s.End, s.Length, s.GroupId);

    private static int ReadPngInt(byte[] png, int offset) =>
        (png[offset] << 24) | (png[offset + 1] << 16) | (png[offset + 2] << 8) | png[offset + 3];

    private static Dictionary<string, JsonElement> Args(params (string Name, object? Value)[] args)
    {
        var dict = new Dictionary<string, JsonElement>();
        foreach (var (name, value) in args)
            dict[name] = JsonSerializer.SerializeToElement(value, AutomationProtocol.Json);
        return dict;
    }

    private static JsonElement ParseEnvelope(CallToolResult result)
    {
        var text = result.Content.OfType<TextContentBlock>().First().Text;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    /// <summary>WPF needs STA; a dispatcher loop lets async window/pipe work stay on the UI thread.</summary>
    private static void OnStaAsync(Func<Task> action, int timeoutSeconds = 60)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            Exception? actionError = null;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try { await action(); }
                catch (Exception ex) { actionError = ex; }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
            error = actionError;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(timeoutSeconds)), "STA async test timed out");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
