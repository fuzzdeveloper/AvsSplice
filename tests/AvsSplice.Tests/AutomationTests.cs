// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using AvsSplice.Mcp;

namespace AvsSplice.Tests;

public sealed class AutomationContractTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("avssplice-auto-");

    public void Dispose()
    {
        try { _dir.Delete(true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task FramingRoundTripsSyncAndAsync()
    {
        var response = AutomationResponse.Success("abc", new { value = 42, nested = new[] { "a", "b" } });
        using var stream = new MemoryStream();
        AutomationFraming.WriteMessage(stream, response);
        stream.Position = 0;
        using (var doc = AutomationFraming.ReadMessage(stream))
        {
            Assert.NotNull(doc);
            var copy = doc!.RootElement.Deserialize<AutomationResponse>(AutomationProtocol.Json);
            Assert.NotNull(copy);
            Assert.Equal("abc", copy!.Id);
            Assert.True(copy.Ok);
            Assert.Equal(42, copy.Data!.Value.GetProperty("value").GetInt32());
        }
        stream.Position = 0;
        await AutomationFraming.WriteMessageAsync(stream, response);
        stream.Position = 0;
        using (var doc = await AutomationFraming.ReadMessageAsync(stream))
        {
            Assert.NotNull(doc);
            Assert.True(doc!.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("abc", doc.RootElement.GetProperty("id").GetString());
        }
    }

    [Fact]
    public void FramingRejectsOversizedLength()
    {
        using var stream = new MemoryStream();
        stream.Write(BitConverter.GetBytes(AutomationFraming.MaxMessageBytes + 1));
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => AutomationFraming.ReadMessage(stream));
    }

    [Fact]
    public void DiscoveryStoreRoundTripsUpdatesAndDeletes()
    {
        string folder = Path.Combine(_dir.FullName, "instances");
        var info = new AutomationDiscoveryInfo
        {
            InstanceId = "inst1",
            Pid = Environment.ProcessId,
            PipeName = "AvsSplice.Test.pipe",
            AppVersion = "1.0.0",
            ProtocolVersion = AutomationProtocol.Version,
            Token = "secret",
            ProjectPath = @"C:\p\demo.avsproj",
            ProjectTitle = "demo",
            StartedUtc = DateTimeOffset.UtcNow,
        };
        AutomationDiscoveryStore.Write(folder, info);
        var read = Assert.Single(AutomationDiscoveryStore.ReadAll(folder));
        Assert.Equal("inst1", read.Info.InstanceId);
        Assert.Equal("secret", read.Info.Token);
        Assert.Equal(@"C:\p\demo.avsproj", read.Info.ProjectPath);

        info.ProjectTitle = "renamed";
        AutomationDiscoveryStore.Write(folder, info);
        Assert.Equal("renamed", Assert.Single(AutomationDiscoveryStore.ReadAll(folder)).Info.ProjectTitle);
        Assert.Single(Directory.GetFiles(folder));
        Assert.False(AutomationDiscoveryStore.TryDeleteStaleIfProcessGone(
            AutomationDiscoveryStore.FilePath(folder, info.InstanceId), info));

        AutomationDiscoveryStore.Delete(folder, info.InstanceId);
        Assert.Empty(AutomationDiscoveryStore.ReadAll(folder));
    }

    [Fact]
    public void DiscoveryStoreRemovesRecordsOfDeadProcesses()
    {
        string folder = Path.Combine(_dir.FullName, "instances");
        var info = new AutomationDiscoveryInfo
        {
            InstanceId = "dead",
            Pid = 0,
            PipeName = "AvsSplice.Test.dead",
            AppVersion = "1",
            ProtocolVersion = 1,
            Token = "t",
            StartedUtc = DateTimeOffset.UtcNow,
        };
        AutomationDiscoveryStore.Write(folder, info);
        string file = AutomationDiscoveryStore.FilePath(folder, info.InstanceId);
        Assert.True(AutomationDiscoveryStore.TryDeleteStaleIfProcessGone(file, info));
        Assert.False(File.Exists(file));
        Assert.Empty(AutomationDiscoveryStore.ReadAll(folder));
    }

    [Fact]
    public void OperationCatalogFiltersCategoriesAndUsesProjectEnumNames()
    {
        var all = OperationCatalog.Describe();
        Assert.Equal(AutomationProtocol.Version, all.ProtocolVersion);
        Assert.Contains(all.Operations, o => o.Name == "main.add_media");
        Assert.Contains(all.Operations, o => o.Name == "project.update_custom_code");
        Assert.Contains(all.Operations, o => o.Name == "main.add_group");
        Assert.Contains(all.Operations, o => o.Name == "main.ungroup");
        Assert.Equal(7, all.Operations.Count(o => o.Category == "motion"));
        Assert.Contains(all.Operations, o => o.Name == "overlay.add_media" && o.Fields.Any(f => f.Name == "in"));
        var updateSeg = all.Operations.Single(o => o.Name == "main.update_segment");
        var updateSegPatch = updateSeg.Fields.Single(f => f.Name == "patch");
        Assert.NotNull(updateSegPatch.Properties);
        Assert.Contains(updateSegPatch.Properties!, f => f.Name == "blankColor");
        Assert.DoesNotContain(updateSeg.Fields, f => f.Name == "blankColor");
        var setTrans = all.Operations.Single(o => o.Name == "main.set_transition");
        var transField = setTrans.Fields.Single(f => f.Name == "transition");
        Assert.NotNull(transField.Properties);
        Assert.Contains(transField.Properties!, f => f.Name == "kind");
        Assert.DoesNotContain(setTrans.Fields, f => f.Name == "kind");
        var audio = all.Operations.Single(o => o.Name == "audio.add");
        Assert.Contains(audio.Fields, f => f.Name == "in");
        Assert.DoesNotContain(audio.Fields, f => f.Name == "out");

        var text = OperationCatalog.Describe("text");
        Assert.NotEmpty(text.Operations);
        Assert.All(text.Operations, o => Assert.Equal("text", o.Category));
        var single = OperationCatalog.Describe(operation: "main.add_media");
        Assert.Equal("main.add_media", Assert.Single(single.Operations).Name);
        Assert.Null(single.Common);
        var singleJson = JsonSerializer.SerializeToElement(single, AutomationProtocol.Json);
        Assert.False(singleJson.TryGetProperty("common", out _));
        Assert.True(singleJson.GetProperty("operations")[0].TryGetProperty("fields", out _));
        var singleWithCommon = OperationCatalog.Describe(operation: "main.add_media", includeCommon: true);
        Assert.True(singleWithCommon.Common.ContainsKey("envelope"));
        Assert.True(singleWithCommon.Common.ContainsKey("audioLevels"));
        var categoryNoCommon = OperationCatalog.Describe("main", includeCommon: false);
        Assert.Null(categoryNoCommon.Common);
        Assert.NotEmpty(categoryNoCommon.Operations);
        var audioAdd = all.Operations.Single(o => o.Name == "audio.add");
        Assert.Contains("clip", audioAdd.Fields.Single(f => f.Name == "volume").Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("main track", audioAdd.Fields.Single(f => f.Name == "mainVolume").Description, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(OperationCatalog.Describe("text", "main.add_media").Operations);
        Assert.True(singleWithCommon.Common.ContainsKey("customCode"));
        Assert.True(singleWithCommon.Common.ContainsKey("keyframes"));
        Assert.True(singleWithCommon.Common.ContainsKey("outcome"));
        Assert.True(singleWithCommon.Common.ContainsKey("categories"));
        Assert.True(singleWithCommon.Common.ContainsKey("composition"));
        Assert.True(singleWithCommon.Common.ContainsKey("enums"));
        Assert.Contains("itemId", singleWithCommon.Common["aliases"]!.ToString());
        var allJson = JsonSerializer.SerializeToElement(all, AutomationProtocol.Json);
        Assert.All(allJson.GetProperty("operations").EnumerateArray(), op =>
            Assert.False(op.TryGetProperty("notes", out _)));
        var compact = OperationCatalog.Describe(compact: true);
        Assert.True(compact.Compact);
        Assert.Null(compact.Common);
        Assert.Equal(all.Operations.Count, compact.Operations.Count);
        Assert.All(compact.Operations, o => Assert.Null(o.Fields));
        Assert.All(compact.Operations, o => Assert.Null(o.Notes));
        var compactJson = JsonSerializer.SerializeToElement(compact, AutomationProtocol.Json);
        Assert.False(compactJson.TryGetProperty("common", out _));
        Assert.All(compactJson.GetProperty("operations").EnumerateArray(), op =>
        {
            Assert.False(op.TryGetProperty("fields", out _));
            Assert.False(op.TryGetProperty("notes", out _));
            Assert.True(op.TryGetProperty("summary", out _));
            Assert.True(op.TryGetProperty("returns", out _));
        });
        Assert.All(all.Operations, o => Assert.NotEmpty(o.Fields));
        static IEnumerable<OperationField> Flatten(IEnumerable<OperationField> fields)
        {
            foreach (var f in fields)
            {
                yield return f;
                if (f.Properties != null)
                    foreach (var sub in Flatten(f.Properties))
                        yield return sub;
            }
        }
        Assert.All(all.Operations.SelectMany(o => Flatten(o.Fields)), f =>
            Assert.False(string.IsNullOrWhiteSpace(f.Description)));
        var updateSettings = all.Operations.Single(o => o.Name == "project.update_settings");
        Assert.DoesNotContain(updateSettings.Fields, f => f.Name == "as");
        Assert.DoesNotContain(updateSettings.Fields, f => f.Name == "timelineId");
        var updateSettingsPatch = updateSettings.Fields.Single(f => f.Name == "patch").Properties!;
        var addMedia = all.Operations.Single(o => o.Name == "main.add_media");
        Assert.Equal(0, addMedia.Fields.Single(f => f.Name == "in").Default);
        Assert.Equal(1.0, addMedia.Fields.Single(f => f.Name == "volume").Default);
        Assert.Contains("get_state", addMedia.Fields.Single(f => f.Name == "mediaId").Description);
        var pixel = updateSettingsPatch.Single(f => f.Name == "pixelType").Enum!;
        Assert.Contains("yV12", pixel);
        Assert.DoesNotContain(all.Operations.Single(o => o.Name == "project.update_custom_code").Fields,
            f => f.Name == "timelineId");
        Assert.Contains(updateSegPatch.Properties!, f => f.Name == "customCode");
        Assert.Contains(all.Operations.Single(o => o.Name == "text.add").Fields, f => f.Name == "customCode");
        Assert.Contains(all.Operations.Single(o => o.Name == "overlay.update").Fields.Single(f => f.Name == "patch").Properties!, f => f.Name == "customCode");
        Assert.Contains(all.Operations.Single(o => o.Name == "audio.update").Fields.Single(f => f.Name == "patch").Properties!, f => f.Name == "customCode");
        var setPosition = all.Operations.Single(o => o.Name == "motion.set_position");
        Assert.Equal(["linear", "easeIn", "easeOut", "smooth"],
            setPosition.Fields.Single(f => f.Name == "easing").Enum);
        Assert.Equal(["overlay", "text"],
            setPosition.Fields.Single(f => f.Name == "itemKind").Enum);
        Assert.Equal("yV12", JsonNamingPolicy.CamelCase.ConvertName(nameof(PixelType.YV12)));
        var loader = updateSettingsPatch.Single(f => f.Name == "sourceLoader").Enum!;
        Assert.Contains(JsonNamingPolicy.CamelCase.ConvertName(nameof(SourceLoader.FFMS2)), loader);
        Assert.Contains(JsonNamingPolicy.CamelCase.ConvertName(nameof(SourceLoader.LSMASHWorks)), loader);
    }

    [Fact]
    public void ScriptProblemsCarryTimelineAndItemIds()
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "missing", In = 0, Out = 9 });
        p.Timeline.Audio.Add(new AudioClip { Id = "a1", MediaId = "missing-audio", Start = 0, In = 0, Out = 4 });
        p.Timeline.Overlays.Add(new OverlayItem { Id = "o1", Kind = OverlayKind.Box, Start = 2, Length = 4 });
        var g = ScriptGenerator.Generate(p);
        Assert.Contains(g.Errors, e => e.Kind == ScriptProblemKind.Video && e.TimelineId == "root" && e.ItemId == "s1");
        Assert.Contains(g.Errors, e => e.Kind == ScriptProblemKind.Audio && e.TimelineId == "root" && e.ItemId == "a1");
        Assert.Contains(g.Errors, e => e.Kind == ScriptProblemKind.Overlay && e.TimelineId == "root" && e.ItemId == "o1");

        var grouped = new Project();
        var group = new Group { Id = "g1", Content = new Timeline() };
        group.Content.Main.Add(new Segment { Id = "gs1", MediaId = "missing-in-group", In = 0, Out = 9 });
        grouped.Groups.Add(group);
        grouped.Timeline.Main.Add(new Segment { Id = "rootGroupClip", GroupId = "g1", Label = "Scene", In = 0, Out = 9 });
        var gg = ScriptGenerator.Generate(grouped);
        Assert.Contains(gg.Errors, e => e.TimelineId == "g1" && e.ItemId == "gs1");
        Assert.Contains(ScriptGenerator.GenerateGroup(grouped, group).Errors, e => e.TimelineId == "g1" && e.ItemId == "gs1");

        var warningProject = new Project();
        warningProject.Timeline.Main.Add(new Segment { Id = "main1", BlankColor = 0x000000, In = 0, Out = 9 });
        warningProject.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "lateOverlay", Kind = OverlayKind.Box, Start = 20, Length = 5, Width = 10, Height = 10,
        });
        var wg = ScriptGenerator.Generate(warningProject);
        Assert.Contains(wg.Warnings, w => w.ItemId == "lateOverlay" && w.TimelineId == "root");
    }

    [Fact]
    public async Task BridgeReportsDiscoveryErrorsWithoutAnApp()
    {
        string folder = Path.Combine(_dir.FullName, "empty-instances");
        var bridge = new BridgeSession(folder);
        var listed = await bridge.CallToolAsync("list_instances", null);
        Assert.NotEqual(true, listed.IsError);
        var listJson = JsonSerializer.Deserialize<JsonElement>(
            ((ModelContextProtocol.Protocol.TextContentBlock)listed.Content[0]).Text);
        Assert.True(listJson.GetProperty("ok").GetBoolean());
        Assert.Empty(listJson.GetProperty("data").GetProperty("instances").EnumerateArray());

        var missing = await bridge.CallToolAsync("get_state", null);
        Assert.True(missing.IsError);
        var missingJson = JsonSerializer.Deserialize<JsonElement>(
            ((ModelContextProtocol.Protocol.TextContentBlock)missing.Content[0]).Text);
        Assert.Equal("noInstances", missingJson.GetProperty("error").GetProperty("code").GetString());

        var unknown = await bridge.CallToolAsync("not_a_tool", null);
        Assert.True(unknown.IsError);
        var unknownJson = JsonSerializer.Deserialize<JsonElement>(
            ((ModelContextProtocol.Protocol.TextContentBlock)unknown.Content[0]).Text);
        Assert.Equal("unknownTool", unknownJson.GetProperty("error").GetProperty("code").GetString());

        var selectArgs = new Dictionary<string, JsonElement>
        {
            ["instanceId"] = JsonSerializer.SerializeToElement("nope"),
        };
        var sel = await bridge.CallToolAsync("select_instance", selectArgs);
        Assert.True(sel.IsError);
        var selJson = JsonSerializer.Deserialize<JsonElement>(
            ((ModelContextProtocol.Protocol.TextContentBlock)sel.Content[0]).Text);
        Assert.Equal("instanceNotFound", selJson.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(selJson.GetProperty("error").GetProperty("details").GetProperty("instances").EnumerateArray());
    }

    [Fact]
    public void McpToolListExposesCurrentSurface()
    {
        var names = AutomationTools.All().Select(t => t.Name).ToList();
        Assert.Equal(
        [
            "list_instances", "select_instance", "get_state", "get_project", "describe_operations",
            "validate_script", "get_script", "capture_frame", "set_view",
            "apply_operations", "undo", "redo", "select_items", "set_playhead",
            "open_group", "close_group",
            "project_new", "project_open", "project_save", "project_save_as",
            "media_import", "media_refresh", "media_relink", "media_remove", "media_set_audio_replacement",
            "job_status", "job_cancel", "export_options", "export_start",
            "analyze_beats", "get_audio_envelope",
        ], names);
        Assert.All(AutomationTools.All(), t => Assert.Equal(JsonValueKind.Object, t.InputSchema.ValueKind));
        Assert.All(AutomationTools.All(), t =>
            Assert.DoesNotContain("phase", t.Description ?? "", StringComparison.OrdinalIgnoreCase));
        var applyProperties = AutomationTools.All().Single(t => t.Name == "apply_operations")
            .InputSchema.GetProperty("properties");
        Assert.True(applyProperties.TryGetProperty("operations", out _));
        Assert.True(applyProperties.TryGetProperty("ifRevision", out _));
        Assert.Equal("operations", Assert.Single(
            AutomationTools.All().Single(t => t.Name == "apply_operations")
                .InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!)));

        var validateProperties = AutomationTools.All().Single(t => t.Name == "validate_script")
            .InputSchema.GetProperty("properties");
        Assert.True(validateProperties.TryGetProperty("timelineId", out _));
        Assert.False(validateProperties.TryGetProperty("scope", out _));
        var scriptProperties = AutomationTools.All().Single(t => t.Name == "get_script")
            .InputSchema.GetProperty("properties");
        Assert.True(scriptProperties.TryGetProperty("timelineId", out _));
        Assert.False(scriptProperties.TryGetProperty("scope", out _));
        var describeProperties = AutomationTools.All().Single(t => t.Name == "describe_operations")
            .InputSchema.GetProperty("properties");
        Assert.True(describeProperties.TryGetProperty("operation", out _));
        Assert.True(describeProperties.TryGetProperty("category", out _));
        Assert.True(describeProperties.TryGetProperty("compact", out _));
        Assert.True(describeProperties.TryGetProperty("includeCommon", out _));
        var undoProperties = AutomationTools.All().Single(t => t.Name == "undo")
            .InputSchema.GetProperty("properties");
        Assert.True(undoProperties.TryGetProperty("ifRevision", out _));
        Assert.Contains("motion",
            describeProperties.GetProperty("category").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        var openProps = AutomationTools.All().Single(t => t.Name == "open_group").InputSchema.GetProperty("properties");
        Assert.True(openProps.TryGetProperty("groupId", out _));
        Assert.True(openProps.TryGetProperty("segmentId", out _));
        var openSchema = AutomationTools.All().Single(t => t.Name == "open_group").InputSchema;
        Assert.False(openSchema.TryGetProperty("oneOf", out _));
        Assert.False(openSchema.TryGetProperty("anyOf", out _));
        Assert.Equal(JsonValueKind.Object, openProps.GetProperty("groupId").ValueKind);
        Assert.Equal(JsonValueKind.Object, openProps.GetProperty("segmentId").ValueKind);
        var closeProps = AutomationTools.All().Single(t => t.Name == "close_group").InputSchema.GetProperty("properties");
        Assert.True(closeProps.TryGetProperty("all", out _));
        var importProps = AutomationTools.All().Single(t => t.Name == "media_import").InputSchema.GetProperty("properties");
        Assert.True(importProps.TryGetProperty("paths", out _));
        Assert.True(importProps.TryGetProperty("waitSeconds", out _));
        var refreshProps = AutomationTools.All().Single(t => t.Name == "media_refresh").InputSchema.GetProperty("properties");
        Assert.True(refreshProps.TryGetProperty("mediaId", out _));
        Assert.True(refreshProps.TryGetProperty("waitSeconds", out _));
        var relinkProps = AutomationTools.All().Single(t => t.Name == "media_relink").InputSchema.GetProperty("properties");
        Assert.True(relinkProps.TryGetProperty("mediaId", out _));
        Assert.True(relinkProps.TryGetProperty("path", out _));
        var removeProps = AutomationTools.All().Single(t => t.Name == "media_remove").InputSchema.GetProperty("properties");
        Assert.True(removeProps.TryGetProperty("mediaId", out _));
        Assert.True(removeProps.TryGetProperty("removeUses", out _));
        var audioReplacementProps = AutomationTools.All().Single(t => t.Name == "media_set_audio_replacement").InputSchema.GetProperty("properties");
        Assert.True(audioReplacementProps.TryGetProperty("replacementId", out _));
        var jobStatusProps = AutomationTools.All().Single(t => t.Name == "job_status").InputSchema.GetProperty("properties");
        Assert.True(jobStatusProps.TryGetProperty("jobId", out _));
        Assert.True(jobStatusProps.TryGetProperty("waitSeconds", out _));
        var jobCancelProps = AutomationTools.All().Single(t => t.Name == "job_cancel").InputSchema.GetProperty("properties");
        Assert.True(jobCancelProps.TryGetProperty("jobId", out _));
        var exportOptionsSchema = AutomationTools.All().Single(t => t.Name == "export_options").InputSchema;
        Assert.True(exportOptionsSchema.GetProperty("properties").TryGetProperty("instanceId", out _));
        var exportStartProps = AutomationTools.All().Single(t => t.Name == "export_start").InputSchema.GetProperty("properties");
        foreach (string property in new[] { "settings", "base", "outputPath", "range", "snapshot", "overwrite", "waitSeconds" })
            Assert.True(exportStartProps.TryGetProperty(property, out _), property);
        var exportStart = AutomationTools.All().Single(t => t.Name == "export_start");
        Assert.Contains("targetExists", exportStart.Description);
        Assert.Contains("single-export gate", exportStart.Description);
        Assert.Contains("default", exportStart.Description);

        var analyzeBeatsProps = AutomationTools.All().Single(t => t.Name == "analyze_beats").InputSchema.GetProperty("properties");
        foreach (string property in new[]
        {
            "mediaId", "timelineId", "itemId", "startFrame", "endFrame",
            "minBpm", "maxBpm", "bpmHint", "beatsPerBar", "downbeatOffset", "downbeatsOnly",
            "includeOnsets", "onsetBand", "minOnsetStrength", "includeSections",
            "outputPath", "overwrite", "instanceId",
        })
            Assert.True(analyzeBeatsProps.TryGetProperty(property, out _), property);
        var analyzeBeats = AutomationTools.All().Single(t => t.Name == "analyze_beats");
        Assert.Contains("~50k tokens", analyzeBeats.Description);
        Assert.Contains("outputPath", analyzeBeats.Description);
        Assert.Contains("targetExists", analyzeBeats.Description);
        Assert.Contains("first media-bin item's folder", analyzeBeatsProps.GetProperty("outputPath").GetProperty("description").GetString());

        var envelopeProps = AutomationTools.All().Single(t => t.Name == "get_audio_envelope").InputSchema.GetProperty("properties");
        foreach (string property in new[]
        {
            "mediaId", "timelineId", "itemId", "startFrame", "endFrame",
            "bucketFrames", "maxBuckets", "silenceThresholdDb", "minSilenceSeconds", "instanceId",
        })
            Assert.True(envelopeProps.TryGetProperty(property, out _), property);

        var getState = AutomationTools.All().Single(t => t.Name == "get_state");
        Assert.Contains("project.path is null while the project is untitled", getState.Description);
        Assert.Contains("first media-bin item's folder", getState.Description);
        Assert.Contains("analyze_beats outputPath", getState.Description);
        Assert.Contains("NOT the source file's native-fps frame count", getState.Description);
        Assert.Contains("source probe duration in seconds", getState.Description);
        Assert.DoesNotContain("intrinsic video frame count", getState.Description);
        Assert.DoesNotContain("stays 8 as a placeholder", getState.Description);
        var exportOptions = AutomationTools.All().Single(t => t.Name == "export_options");
        Assert.Contains("fdkAac", exportOptions.Description);
        Assert.Contains("ffmpegAac", exportOptions.Description);
        Assert.Contains("flac", exportOptions.Description);
        Assert.DoesNotContain("\"fdk\"", exportOptions.Description);
        var selectItems = AutomationTools.All().Single(t => t.Name == "select_items");
        Assert.DoesNotContain("empty items with both false is a no-op", selectItems.Description);
        Assert.Equal(1, applyProperties.GetProperty("operations").GetProperty("minItems").GetInt32());
        var mediaImport = AutomationTools.All().Single(t => t.Name == "media_import");
        Assert.Contains("ok:true is only envelope success", mediaImport.Description);
        Assert.Contains("state failed or cancelled", mediaImport.Description);
        Assert.Contains("first media-bin item's folder", mediaImport.Description);
        Assert.Contains("not the source file's native-fps frame count", mediaImport.Description);
        var mediaRelink = AutomationTools.All().Single(t => t.Name == "media_relink");
        Assert.Contains("first media-bin item's folder", mediaRelink.Description);
        Assert.Contains("ok:true/isError do not indicate work success", mediaRelink.Description);
        Assert.Contains("never the MCP client's working directory", exportStart.Description);
        Assert.Contains("ok:true/isError do not mean the export succeeded", exportStart.Description);
    }

    [Fact]
    public void JobStateOmitsAbsentOptionalFields()
    {
        var queued = JsonSerializer.SerializeToElement(new JobState
        {
            JobId = "j1",
            Kind = "mediaImport",
            State = "queued",
        }, AutomationProtocol.Json);
        Assert.Equal("j1", queued.GetProperty("jobId").GetString());
        Assert.False(queued.TryGetProperty("progress", out _));
        Assert.False(queued.TryGetProperty("step", out _));
        Assert.False(queued.TryGetProperty("warnings", out _));
        Assert.False(queued.TryGetProperty("result", out _));
        Assert.False(queued.TryGetProperty("error", out _));
        var failed = JsonSerializer.SerializeToElement(new JobState
        {
            JobId = "j2",
            Kind = "export",
            State = "failed",
            Error = new AutomationError { Code = "operationFailed", Message = "bad" },
        }, AutomationProtocol.Json);
        Assert.Equal("operationFailed", failed.GetProperty("error").GetProperty("code").GetString());
        Assert.False(failed.TryGetProperty("result", out _));
    }
}
