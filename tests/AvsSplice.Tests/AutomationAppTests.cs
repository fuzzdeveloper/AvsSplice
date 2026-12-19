// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO.Pipes;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core;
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
            Assert.True(catalogOne.Common.ContainsKey("envelope"));
            var badOperation = await client.SendRequestAsync(AutomationProtocol.Methods.DescribeOperations,
                new { operation = "main.no_such_operation" });
            Assert.False(badOperation.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.InvalidParams, badOperation.Error!.Code);

            var validateRootResponse = await client.SendRequestAsync(AutomationProtocol.Methods.Validate);
            Assert.True(validateRootResponse.Ok, validateRootResponse.Error?.Message);
            var validateRoot = JsonSerializer.Deserialize<ValidateResult>(
                validateRootResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(validateRoot.Valid);
            Assert.Equal(40, validateRoot.FrameCount);
            Assert.Equal("project", validateRoot.Scope);
            Assert.Equal("root", validateRoot.TimelineId);
            Assert.Empty(validateRoot.Problems.Errors);
            var validateExplicitRoot = await client.SendRequestAsync(AutomationProtocol.Methods.Validate, new { timelineId = "root" });
            var validateExplicitRootResult = JsonSerializer.Deserialize<ValidateResult>(
                validateExplicitRoot.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.Equal("project", validateExplicitRootResult.Scope);
            Assert.Equal("root", validateExplicitRootResult.TimelineId);

            var validateGroupResponse = await client.SendRequestAsync(AutomationProtocol.Methods.Validate, new { timelineId = "g1" });
            var validateGroup = JsonSerializer.Deserialize<ValidateResult>(
                validateGroupResponse.Data!.Value.GetRawText(), AutomationProtocol.Json)!;
            Assert.True(validateGroup.Valid);
            Assert.Equal(10, validateGroup.FrameCount);
            Assert.Equal("timeline", validateGroup.Scope);
            Assert.Equal("g1", validateGroup.TimelineId);
            var validateMissing = await client.SendRequestAsync(AutomationProtocol.Methods.Validate, new { timelineId = "nope" });
            Assert.False(validateMissing.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.TimelineNotFound, validateMissing.Error!.Code);
            var rejectedScope = await client.SendRequestAsync(AutomationProtocol.Methods.Validate, new { scope = "g1" });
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
            var badValidate = await client.SendRequestAsync(AutomationProtocol.Methods.Validate);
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

            var unknownMethod = await client.SendRequestAsync("apply_operations", new { });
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
    public void OptionsDialogLoadsWithAutomationCheckbox() => OnStaAsync(() =>
    {
        var dialog = new AvsSplice.App.Dialogs.OptionsDialog(new AppSettings { AutomationEnabled = false }, true);
        try
        {
            var box = (CheckBox)dialog.FindName("AutomationEnabledBox");
            Assert.NotNull(box);
            Assert.True(box.IsChecked);
        }
        finally
        {
            try { dialog.Close(); } catch { /* never shown */ }
        }
        return Task.CompletedTask;
    });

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

            var validate = await bridge.CallToolAsync("validate", Args(("timelineId", "g1")));
            Assert.NotEqual(true, validate.IsError);
            Assert.Equal(10, ParseEnvelope(validate).GetProperty("data").GetProperty("frameCount").GetInt32());
            var rejectedScope = await bridge.CallToolAsync("validate", Args(("scope", "g1")));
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
