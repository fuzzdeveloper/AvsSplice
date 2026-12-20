// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AvsSplice.App.Automation;
using AvsSplice.App.Controls;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using AvsSplice.FrameServer;

namespace AvsSplice.App;

public partial class MainWindow
{
    private const long AutomationIndicatorLingerMs = 5000;
    private AutomationServer? _automationServer;
    private DispatcherTimer? _automationIndicatorTimer;
    private bool _automationCliFlag;
    private long _projectRevision;
    private long _viewRevision;
    private Task _previewReloadTask = Task.CompletedTask;

    internal long ProjectRevision => _projectRevision;
    internal long ViewRevision => _viewRevision;
    internal AutomationRevisions CurrentRevisions => new()
    {
        ProjectRevision = _projectRevision,
        ViewRevision = _viewRevision,
    };

    internal void TouchProject() => _projectRevision++;
    internal void TouchView() => _viewRevision++;

    private string ProjectTitle => _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : "Untitled";

    // ---- Endpoint lifecycle -------------------------------------------------------------

    private bool AutomationRequested => _settings.AutomationEnabled || _automationCliFlag;

    private void InitAutomation()
    {
        if (AutomationRequested) StartAutomationServer();
        else UpdateAutomationIndicator();
    }

    internal bool StartAutomationServer(string? instancesFolder = null)
    {
        if (_automationServer != null) return true;
        try
        {
            var service = new AutomationService(this);
            var server = new AutomationServer(service, _projectPath, ProjectTitle, instancesFolder);
            server.StatusChanged += OnAutomationStatusChanged;
            _automationServer = server;
            server.Start();
            UpdateAutomationIndicator();
            return true;
        }
        catch (Exception ex)
        {
            App.Log($"Start automation endpoint: {ex}");
            _automationServer?.Dispose();
            _automationServer = null;
            SetStatus("Could not start the AI automation endpoint.");
            UpdateAutomationIndicator();
            return false;
        }
    }

    internal void StopAutomationServer()
    {
        if (_automationServer is not { } server) return;
        server.StatusChanged -= OnAutomationStatusChanged;
        _automationServer = null;
        server.Dispose();
        UpdateAutomationIndicator();
    }

    internal void SyncAutomationServer()
    {
        if (AutomationRequested) StartAutomationServer();
        else StopAutomationServer();
        UpdateAutomationIndicator();
    }

    private void OnAutomationStatusChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) UpdateAutomationIndicator();
        else
        {
            try { Dispatcher.BeginInvoke(UpdateAutomationIndicator); }
            catch (TaskCanceledException) { /* dispatcher is shutting down */ }
        }
    }

    private void UpdateAutomationIndicator()
    {
        if (AutomationStatus == null) return;
        if (_automationServer is not { } server)
        {
            StopAutomationIndicatorTimer();
            AutomationStatus.Visibility = Visibility.Collapsed;
            AutomationStatus.Text = "";
            AutomationStatus.ToolTip = null;
            return;
        }

        long now = Environment.TickCount64;
        bool connected = server.ClientCount > 0;
        long remainingMs = connected
            ? 0
            : AutomationIndicatorLingerMs - (now - server.LastClientActivityTick);
        bool active = connected || remainingMs > 0;
        if (active && !connected)
            ScheduleAutomationIndicatorTimer(remainingMs);
        else
            StopAutomationIndicatorTimer();

        AutomationStatus.Visibility = Visibility.Visible;
        AutomationStatus.Text = active ? "MCP: active" : "MCP: listening";
        AutomationStatus.Foreground = active
            ? new SolidColorBrush(Color.FromRgb(0x8B, 0xC3, 0x4A))
            : new SolidColorBrush(Color.FromRgb(0xF7, 0xB6, 0x4B));
        AutomationStatus.ToolTip = "Local MCP automation endpoint is enabled (File → Options). While active, an MCP client has full control of the editor.";
    }

    private void ScheduleAutomationIndicatorTimer(long delayMs)
    {
        if (_automationIndicatorTimer == null)
        {
            _automationIndicatorTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _automationIndicatorTimer.Tick += OnAutomationIndicatorTimerTick;
        }
        _automationIndicatorTimer.Stop();
        _automationIndicatorTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, delayMs) + 10);
        _automationIndicatorTimer.Start();
    }

    private void StopAutomationIndicatorTimer() => _automationIndicatorTimer?.Stop();

    private void OnAutomationIndicatorTimerTick(object? sender, EventArgs e)
    {
        _automationIndicatorTimer?.Stop();
        UpdateAutomationIndicator();
    }

    private void UpdateAutomationDiscovery() => _automationServer?.UpdateProject(_projectPath, ProjectTitle);

    // ---- Blocking dialogs ---------------------------------------------------------------

    private DialogState? GetBlockingDialog()
    {
        IntPtr mainHandle = new WindowInteropHelper(this).Handle;
        if (mainHandle == IntPtr.Zero) return null;
        if (NativeMethods.IsWindowEnabled(mainHandle)) return null;

        if (Application.Current?.Windows is { } windows)
        {
            foreach (Window window in windows)
            {
                if (ReferenceEquals(window, this) || !window.IsVisible) continue;
                if (window.Owner == this)
                    return new DialogState { Kind = "wpfDialog", Title = window.Title };
            }
        }

        DialogState? native = null;
        NativeMethods.EnumThreadWindows(NativeMethods.GetCurrentThreadId(), (hWnd, _) =>
        {
            if (hWnd == mainHandle || !NativeMethods.IsWindowVisible(hWnd)) return true;
            string cls = NativeMethods.ClassName(hWnd);
            string title = NativeMethods.WindowTitle(hWnd);
            if (cls == "#32770" || title.Length > 0)
            {
                native = new DialogState { Kind = cls == "#32770" ? "nativeDialog" : "window", Title = title };
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return native ?? new DialogState { Kind = "modal", Title = "" };
    }

    // ---- Revisions and regeneration flush ------------------------------------------------

    internal async Task FlushPendingRegenerationAsync(bool waitForPreview)
    {
        bool pending = _regenTimer.IsEnabled;
        _regenTimer.Stop();
        if (pending) _ = RegenerateTimeline();
        if (waitForPreview && _previewReloadTask is { IsCompleted: false })
        {
            try { await _previewReloadTask.ConfigureAwait(true); }
            catch { /* regeneration errors are already reported through script problems */ }
        }
    }

    internal GeneratedScript GenerateScriptForAutomation(string? timelineId, bool render444 = false)
    {
        if (timelineId == null || timelineId == "root")
            return ScriptGenerator.Generate(_project, GeneratorOptions(render444));
        if (_project.FindGroup(timelineId) is not { } group)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                $"Timeline '{timelineId}' was not found.", new { timelineId });
        return ScriptGenerator.GenerateGroup(_project, group, GeneratorOptions(render444));
    }

    internal JsonElement AutomationGetProjectJson()
    {
        using var doc = JsonDocument.Parse(ProjectFile.Serialize(_project, null));
        return doc.RootElement.Clone();
    }

    private void FlushRegenTimer()
    {
        bool pending = _regenTimer.IsEnabled;
        _regenTimer.Stop();
        if (pending) _ = RegenerateTimeline();
    }

    internal ValidateResult AutomationValidate(string? timelineId)
    {
        FlushRegenTimer();
        string target = timelineId ?? "root";
        var g = GenerateScriptForAutomation(target, false);
        return new ValidateResult
        {
            Valid = g.Errors.Count == 0,
            FrameCount = g.FrameCount,
            Scope = target == "root" ? "project" : "timeline",
            TimelineId = target,
            Problems = ToProblemsState(g),
            Revisions = CurrentRevisions,
        };
    }

    internal GetScriptResult AutomationGetScript(string? timelineId, int offset, int limit)
    {
        FlushRegenTimer();
        string target = timelineId ?? "root";
        var g = GenerateScriptForAutomation(target, false);
        string normalized = g.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        int total = lines.Length;
        int start = Math.Clamp(offset, 0, total);
        int effectiveLimit = limit > 0 ? limit : total;
        int count = limit > 0 ? Math.Min(limit, total - start) : total - start;
        string text = count > 0 ? string.Join("\n", lines.Skip(start).Take(count)) : "";
        return new GetScriptResult
        {
            Text = text,
            FrameCount = g.FrameCount,
            Scope = target == "root" ? "project" : "timeline",
            TimelineId = target,
            Offset = start,
            Limit = effectiveLimit,
            TotalLines = total,
            Truncated = start + count < total,
            Problems = ToProblemsState(g),
            Revisions = CurrentRevisions,
        };
    }

    internal async Task<JsonElement> AutomationGetStateAsync(string[]? include)
    {
        await FlushPendingRegenerationAsync(false).ConfigureAwait(true);
        var g = GenerateScriptForAutomation(ActiveTimelineId, false);
        var state = BuildState(g);
        var node = (JsonObject)JsonSerializer.SerializeToNode(state, AutomationProtocol.Json)!;
        if (include is { Length: > 0 })
        {
            string[] allowed =
            [
                "revisions", "project", "settings", "media", "timelines", "currentTimeline",
                "groupPath", "selection", "playhead", "view", "undo", "problems", "jobs", "blockingDialog",
            ];
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "revisions" };
            foreach (string raw in include)
            {
                string name = raw.Trim();
                string? key = allowed.FirstOrDefault(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (key == null)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        $"Unknown get_state include section '{raw}'.");
                keep.Add(key);
            }
            foreach (string key in node.Select(p => p.Key).ToList())
                if (!keep.Contains(key)) node.Remove(key);
        }
        return JsonSerializer.SerializeToElement(node, AutomationProtocol.Json);
    }

    private GetStateResult BuildState(GeneratedScript activeScript) => new()
    {
        Revisions = CurrentRevisions,
        Project = new ProjectStateInfo
        {
            Path = _projectPath,
            Title = ProjectTitle,
            Dirty = _dirty,
            FormatPending = _matchFirstClip,
        },
        Settings = BuildSettingsState(_project.Settings),
        Media = BuildMediaSummary(),
        Timelines = BuildTimelines(),
        CurrentTimeline = ActiveTimelineId,
        GroupPath = _levels.Select(l => l.GroupId).ToList(),
        Selection = BuildSelectionState(),
        Playhead = new PlayheadState
        {
            Frame = Timeline.Playhead,
            TimelineId = ActiveTimelineId,
            TimelineLength = TimelineOutputLength(CurrentTimeline),
        },
        View = new ViewState
        {
            Tab = CurrentTabName(),
            SimpleMode = SimpleMode,
            PreviewMode = _mode == PreviewMode.Source ? "source" : "timeline",
        },
        Undo = new UndoState
        {
            CanUndo = _history.CanUndo,
            CanRedo = _history.CanRedo,
            UndoLabel = _history.UndoLabel,
            RedoLabel = _history.RedoLabel,
        },
        Problems = ToProblemsState(activeScript),
        Jobs = _automationJobs.ActiveJobs(),
        BlockingDialog = GetBlockingDialog(),
    };

    private string ActiveTimelineId => CurrentGroup?.Id ?? "root";

    private SettingsState BuildSettingsState(ProjectSettings s) => new()
    {
        Width = s.Width,
        Height = s.Height,
        Fps = ToFpsInfo(s.Fps),
        PixelType = EnumName(s.PixelType),
        PreviewInYv24 = s.PreviewInYv24,
        SourceLoader = EnumName(s.SourceLoader),
        AudioRate = s.AudioRate,
        AudioChannels = s.AudioChannels,
        Fit = EnumName(s.Fit),
        BorderColor = HexColor(s.BorderColor),
        Resizer = s.Resizer,
        DefaultImageFrames = s.DefaultImageFrames,
    };

    private MediaSummary BuildMediaSummary()
    {
        var summary = new MediaSummary { Count = _project.Media.Count };
        foreach (var m in _project.Media)
        {
            var info = m.Info;
            bool hasStatus = _mediaStatus.TryGetValue(m.Id, out var status);
            summary.Items.Add(new MediaStateItem
            {
                Id = m.Id,
                Path = m.Path,
                FileName = m.FileName,
                Kind = EnumName(m.Kind),
                Exists = File.Exists(m.Path),
                IsScript = m.IsScript,
                Container = info is { Container.Length: > 0 } ? info.Container : null,
                DurationSeconds = info is { DurationSeconds: > 0 } ? info.DurationSeconds : null,
                HasVideo = info?.HasVideo,
                HasAudio = info?.HasAudio,
                Width = info is { HasVideo: true } ? info.Width : null,
                Height = info is { HasVideo: true } ? info.Height : null,
                Fps = info is { HasVideo: true, Fps.IsValid: true } ? ToFpsInfo(info.Fps) : null,
                PixelFormat = info is { HasVideo: true } ? info.PixelFormat : null,
                BitDepth = info is { HasVideo: true } ? info.BitDepth : null,
                IsVariableFrameRate = info is { HasVideo: true } ? info.IsVariableFrameRate : null,
                AudioRate = info is { HasAudio: true } ? info.AudioRate : null,
                AudioChannels = info is { HasAudio: true } ? info.AudioChannels : null,
                FrameCount = m.FrameCount,
                Frames = m.FramesAt(_project.Settings.Fps),
                Measured = m.IsMeasured(_project.Settings.Fps),
                AudioReplacementId = m.AudioReplacementId,
                Status = hasStatus ? status.Text : null,
                StatusIsError = hasStatus && status.Error,
            });
        }
        return summary;
    }

    private List<TimelineState> BuildTimelines()
    {
        var paths = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Visit(Timeline tl, List<string> prefix)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.GroupId is not { } gid || paths.ContainsKey(gid)) continue;
                if (_project.FindGroup(gid) is not { } group) continue;
                var path = new List<string>(prefix) { gid };
                paths[gid] = path;
                Visit(group.Content, path);
            }
        }
        Visit(_project.Timeline, []);

        var list = new List<TimelineState>
        {
            BuildTimelineState(_project.Timeline, "root", null, null, []),
        };
        foreach (var group in _project.Groups)
        {
            list.Add(BuildTimelineState(group.Content, group.Id, group.Id, _project.GroupLabel(group),
                paths.TryGetValue(group.Id, out var path) ? path : []));
        }
        return list;
    }

    private TimelineState BuildTimelineState(Timeline tl, string id, string? groupId, string? label, List<string> path)
    {
        var (starts, _) = tl.LayoutMain();
        int length = TimelineOutputLength(tl);
        var state = new TimelineState
        {
            Id = id,
            GroupId = groupId,
            Label = label,
            Path = path,
            Length = length,
            DurationSeconds = _project.Settings.Fps.SecondsFor(length),
            FadeInFrames = tl.FadeInFrames,
            FadeOutFrames = tl.FadeOutFrames,
            FadeInColor = HexColor(tl.FadeInColor),
            FadeOutColor = HexColor(tl.FadeOutColor),
        };
        for (int i = 0; i < tl.Main.Count; i++)
        {
            var seg = tl.Main[i];
            int start = i < starts.Length ? starts[i] : 0;
            state.Main.Add(new SegmentState
            {
                Id = seg.Id,
                MediaId = seg.MediaId,
                GroupId = seg.GroupId,
                IsBlank = seg.IsBlank,
                IsGroup = seg.IsGroup,
                BlankColor = seg.BlankColor is int bc ? HexColor(bc) : null,
                In = seg.In,
                Out = seg.Out,
                SourceLength = seg.SourceLength,
                Start = start,
                End = start + seg.Length - 1,
                Length = seg.Length,
                Fit = seg.Fit is { } fit ? EnumName(fit) : null,
                Label = seg.Label,
                Volume = seg.Volume,
                Speed = seg.Speed,
                Loops = seg.Loops,
                Crop = seg.Crop is { } c ? new CropState { Left = c.Left, Top = c.Top, Right = c.Right, Bottom = c.Bottom } : null,
                TransitionOut = seg.TransitionOut is { } t
                    ? new TransitionState { Kind = EnumName(t.Kind), Frames = t.Frames, Color = HexColor(t.Color) }
                    : null,
                CustomCode = seg.CustomCode.Length > 0 ? seg.CustomCode : null,
            });
        }
        foreach (var o in tl.Overlays)
        {
            state.Overlays.Add(new OverlayState
            {
                Id = o.Id,
                Kind = EnumName(o.Kind),
                MediaId = o.MediaId,
                In = o.In,
                Start = o.Start,
                End = o.End,
                Length = o.Length,
                Lane = o.Lane,
                X = o.X,
                Y = o.Y,
                Width = o.Width,
                Height = o.Height,
                BoxColor = HexColor(o.BoxColor),
                BlurStrength = o.BlurStrength,
                Opacity = o.Opacity,
                FadeIn = o.FadeIn,
                FadeOut = o.FadeOut,
                Mode = EnumName(o.Mode),
                Mask = EnumName(o.Mask),
                KeyColor = HexColor(o.KeyColor),
                KeyTolerance = o.KeyTolerance,
                MaskMediaId = o.MaskMediaId,
                Label = o.Label,
                CustomCode = o.CustomCode.Length > 0 ? o.CustomCode : null,
                Keyframes = o.Keyframes.Select(k => ToKeyframeState(o.Start, k)).ToList(),
            });
        }
        foreach (var t in tl.Texts)
        {
            state.Texts.Add(new TextState
            {
                Id = t.Id,
                Text = t.Text,
                Start = t.Start,
                End = t.End,
                Length = t.Length,
                Lane = t.Lane,
                Font = t.Font,
                Size = t.Size,
                Color = HexColor(t.Color),
                HaloColor = t.HaloColor is int hc ? HexColor(hc) : null,
                Bold = t.Bold,
                Italic = t.Italic,
                Align = t.Align,
                Opacity = t.Opacity,
                X = t.X,
                Y = t.Y,
                FadeIn = t.FadeIn,
                FadeOut = t.FadeOut,
                CustomCode = t.CustomCode.Length > 0 ? t.CustomCode : null,
                Keyframes = t.Keyframes.Select(k => ToKeyframeState(t.Start, k)).ToList(),
            });
        }
        foreach (var a in tl.Audio)
        {
            state.Audio.Add(new AudioState
            {
                Id = a.Id,
                MediaId = a.MediaId,
                Start = a.Start,
                End = a.End,
                Length = a.Length,
                In = a.In,
                Out = a.Out,
                Lane = a.Lane,
                Volume = a.Volume,
                MainVolume = a.MainVolume,
                FadeIn = a.FadeIn,
                FadeOut = a.FadeOut,
                Label = a.Label,
                CustomCode = a.CustomCode.Length > 0 ? a.CustomCode : null,
            });
        }
        return state;
    }

    private static int TimelineOutputLength(Timeline tl)
    {
        if (tl.Main.Count > 0) return tl.LayoutMain().Length;
        return new[] { 0 }
            .Concat(tl.Overlays.Select(o => o.End + 1))
            .Concat(tl.Texts.Select(t => t.End + 1))
            .Concat(tl.Audio.Select(a => a.End + 1))
            .Max();
    }

    private SelectionState BuildSelectionState()
    {
        SelectionState Make(TimelineSel sel)
        {
            var tl = CurrentTimeline;
            string? id = sel.Kind switch
            {
                TimelineItemKind.Segment when (uint)sel.Index < tl.Main.Count => tl.Main[sel.Index].Id,
                TimelineItemKind.Overlay when (uint)sel.Index < tl.Overlays.Count => tl.Overlays[sel.Index].Id,
                TimelineItemKind.Text when (uint)sel.Index < tl.Texts.Count => tl.Texts[sel.Index].Id,
                TimelineItemKind.Audio when (uint)sel.Index < tl.Audio.Count => tl.Audio[sel.Index].Id,
                _ => null,
            };
            return new SelectionState
            {
                Kind = EnumName(sel.Kind),
                Index = sel.Kind == TimelineItemKind.None ? -1 : sel.Index,
                Id = id,
                TimelineId = ActiveTimelineId,
            };
        }
        var primary = Make(Timeline.Selection);
        primary.Multi = Timeline.MultiSelection
            .Where(s => s.Kind != TimelineItemKind.None)
            .Select(Make)
            .ToList();
        return primary;
    }

    private ProblemsState ToProblemsState(GeneratedScript g)
    {
        static ProblemInfo One(ScriptProblem p) => new()
        {
            Severity = p.IsError ? "error" : "warning",
            Message = p.Text,
            Description = p.Describe(),
            Kind = EnumName(p.Kind),
            Variable = p.Variable.Length > 0 ? p.Variable : null,
            Group = p.Group.Length > 0 ? p.Group : null,
            TimelineId = p.TimelineId,
            ItemId = p.ItemId,
        };
        return new ProblemsState
        {
            Errors = g.Errors.Select(One).ToList(),
            Warnings = g.Warnings.Select(One).ToList(),
            ErrorCount = g.Errors.Count,
            WarningCount = g.Warnings.Count,
        };
    }

    private static KeyframeState ToKeyframeState(int itemStart, OverlayKeyframe k) => new()
    {
        Frame = itemStart + k.Frame,
        X = k.X,
        Y = k.Y,
        Easing = EnumName(k.Easing),
    };

    private string CurrentTabName()
    {
        if (ScriptTab.IsSelected) return "script";
        if (SourceTab.IsSelected) return "source";
        return "preview";
    }

    // ---- View control -------------------------------------------------------------------

    internal SetViewResult AutomationSetView(string? tab, bool? simpleMode)
    {
        if (GetBlockingDialog() is { } dialog)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.BlockedByDialog,
                $"A dialog is open in the editor ({dialog.Title}); the user must handle it first.", dialog);

        if (tab != null && tab is not ("preview" or "script" or "source"))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "tab must be preview, script or source.");
        bool effectiveSimple = simpleMode ?? SimpleMode;
        if (tab == "script" && effectiveSimple)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "The Script tab is hidden in Simple mode. Pass simpleMode: false to show it.");
        if (tab == "source" && SelectedMedia == null && _sourceMedia == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "No source media is selected or open.");

        if (simpleMode is bool sm && _settings.SimpleMode != sm)
        {
            _settings.SimpleMode = sm;
            _settings.Save();
            ApplySimpleMode();
            TouchView();
        }
        if (tab != null)
        {
            switch (tab)
            {
                case "preview":
                    if (!PreviewTab.IsSelected || _mode != PreviewMode.Timeline) ShowTimeline();
                    break;
                case "script":
                    if (_mode != PreviewMode.Timeline) ShowTimeline();
                    if (!ScriptTab.IsSelected) CenterTabs.SelectedItem = ScriptTab;
                    break;
                case "source":
                    if (SelectedMedia is { } selected)
                        ShowSelectedSource();
                    else if (_sourceMedia is { } source)
                        ShowSource(source, _sourceSegment, keepFrame: Preview.CurrentFrame);
                    if (!SourceTab.IsSelected)
                        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                            "The Source tab could not be shown for the current selection.");
                    break;
            }
            TouchView();
        }
        return new SetViewResult
        {
            Tab = CurrentTabName(),
            SimpleMode = SimpleMode,
            Revisions = CurrentRevisions,
        };
    }

    // ---- Frame capture ------------------------------------------------------------------

    private sealed record RawCapture(int Frame, int Width, int Height, byte[] Bgra);

    internal async Task<CaptureFrameResult> AutomationCaptureFrameAsync(int? frame, string? timelineId,
        int maxWidth, CancellationToken cancellationToken)
    {
        string targetId = timelineId ?? ActiveTimelineId;
        if (targetId != "root" && _project.FindGroup(targetId) == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                $"Timeline '{targetId}' was not found.", new { timelineId = targetId });
        bool active = targetId == ActiveTimelineId;

        bool pending = _regenTimer.IsEnabled;
        _regenTimer.Stop();
        if (pending) _ = RegenerateTimeline();

        if (frame == null && active)
        {
            if (_previewReloadTask is { IsCompleted: false })
            {
                try { await _previewReloadTask.ConfigureAwait(true); }
                catch { /* script problems are reported by the script itself */ }
            }
            if (targetId == ActiveTimelineId && _mode == PreviewMode.Timeline)
            {
                if (_lastGenerated is { Errors.Count: > 0 } activeErrors)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                        "The composition has script errors; fix them before capturing a frame.",
                        new { timelineId = targetId, problems = ToProblemsState(activeErrors) });
                if (Preview.TryCapturePresentedFrame(out var presented))
                    return SaveCapture(presented.Frame, presented.Width, presented.Height, presented.Bgra,
                        targetId, maxWidth, fromPresentedPreview: true);
            }
        }

        var g = GenerateScriptForAutomation(targetId, render444: _project.Settings.PreviewInYv24);
        if (g.Errors.Count > 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                "The composition has script errors; fix them before capturing a frame.",
                new { timelineId = targetId, problems = ToProblemsState(g) });
        if (g.FrameCount <= 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.NoFrames,
                "The timeline has no frames to capture.", new { timelineId = targetId });

        int chosen;
        if (frame is int requested)
        {
            if (requested < 0 || requested >= g.FrameCount)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    $"frame {requested} is out of range for timeline '{targetId}' (valid 0..{g.FrameCount - 1}).",
                    new { timelineId = targetId, frame = requested, frameCount = g.FrameCount });
            chosen = requested;
        }
        else
        {
            chosen = Math.Clamp(active ? Timeline.Playhead : 0, 0, g.FrameCount - 1);
        }
        string captureDir = Path.Combine(_tempDir, "capture");
        Directory.CreateDirectory(captureDir);
        string scriptPath = Path.Combine(captureDir, $"capture_{Guid.NewGuid():N}.avs");
        File.WriteAllText(scriptPath, g.Text);
        var matrix = Preview.Matrix;
        string workingDir = ProjectWorkingDirectory;
        RawCapture raw;
        try
        {
            raw = await Task.Run(() => RenderFrameWithHost(scriptPath, chosen, matrix, workingDir, cancellationToken),
                cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* temp folder is cleaned on exit */ }
        }
        return SaveCapture(raw.Frame, raw.Width, raw.Height, raw.Bgra, targetId, maxWidth, fromPresentedPreview: false);
    }

    private static RawCapture RenderFrameWithHost(string scriptPath, int frame, PreviewMatrix matrix,
        string workingDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var client = FrameServerClient.Start();
            var info = client.Open(scriptPath, matrix, workingDir);
            if (!info.HasVideo || info.Width <= 0 || info.Height <= 0 || info.FrameCount <= 0)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.NoFrames,
                    "The rendered script produced no video frames.");
            int actual = Math.Clamp(frame, 0, info.FrameCount - 1);
            var data = new byte[info.FrameBytes];
            int delivered = client.GetFrame(actual, data);
            return new RawCapture(delivered, info.Width, info.Height, data);
        }
        catch (AutomationCommandException) { throw; }
        catch (ScriptErrorException ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                "AviSynth script error: " + ex.Message);
        }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.CaptureFailed,
                "Could not render the capture frame: " + ex.Message);
        }
    }

    private CaptureFrameResult SaveCapture(int frame, int width, int height, byte[] bgra, string timelineId,
        int maxWidth, bool fromPresentedPreview)
    {
        string capturesDir = Path.Combine(_tempDir, "captures");
        Directory.CreateDirectory(capturesDir);
        string path = Path.Combine(capturesDir,
            $"capture_{DateTime.UtcNow:yyyyMMdd_HHmmssfff}_{Guid.NewGuid():N}.png");

        BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bgra, width * 4);
        source.Freeze();
        BitmapSource output = source;
        if (maxWidth > 0 && width > maxWidth)
        {
            double scale = (double)maxWidth / width;
            var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            scaled.Freeze();
            output = scaled;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        using (var stream = File.Create(path)) encoder.Save(stream);

        return new CaptureFrameResult
        {
            Path = path,
            Width = output.PixelWidth,
            Height = output.PixelHeight,
            SourceWidth = width,
            SourceHeight = height,
            Frame = frame,
            TimelineId = timelineId,
            FromPresentedPreview = fromPresentedPreview,
            Revisions = CurrentRevisions,
        };
    }

    private static string HexColor(int value) => $"#{value & 0xFFFFFF:X6}";

    private static string EnumName<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString()!);

    private static FpsInfo ToFpsInfo(Rational fps) => new()
    {
        Num = fps.Num,
        Den = fps.Den,
        Value = fps.Value,
        Rational = fps.ToString(),
    };

    private static class NativeMethods
    {
        internal delegate bool EnumThreadDelegate(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool EnumThreadWindows(uint dwThreadId, EnumThreadDelegate lpfn, IntPtr lParam);

        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int maxCount);

        internal static string WindowTitle(IntPtr hWnd)
        {
            var sb = new StringBuilder(512);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        internal static string ClassName(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }
    }
}
