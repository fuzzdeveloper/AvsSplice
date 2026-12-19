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
                operations = new[] { Op("main.add_blank", ("length", 5), ("customCode", "last")) },
            });
            Assert.False(badOpField.Ok);
            Assert.Equal(AutomationProtocol.ErrorCodes.OperationFailed, badOpField.Error!.Code);
            Assert.Equal(0, badOpField.Error.Details!.Value.GetProperty("index").GetInt32());
            Assert.Contains("customCode", badOpField.Error.Message);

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
