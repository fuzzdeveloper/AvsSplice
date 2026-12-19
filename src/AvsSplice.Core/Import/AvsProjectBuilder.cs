// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Import;

internal sealed class AvsProjectBuilder
{
    private readonly Project _project = new();
    private readonly Dictionary<string, MediaItem> _mediaByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AvsImportDiagnostic> _diagnostics;
    private readonly HashSet<string> _reportedVfr = new(StringComparer.OrdinalIgnoreCase);
    private readonly AvsImportOptions _options;
    private Rational _projectFps = Rational.Fps30;

    public AvsProjectBuilder(AvsImportOptions options, List<AvsImportDiagnostic> diagnostics)
    {
        _options = options;
        _diagnostics = diagnostics;
    }

    public Project Build(ClipNode root, SourceLoader? detectedLoader)
    {
        ConfigureSettings(root, detectedLoader);
        PopulateTimeline(_project.Timeline, root, isRoot: true);
        Edits.EnsureUniqueGroupLabels(_project);
        return _project;
    }

    private void Warn(int line, string msg) =>
        _diagnostics.Add(new AvsImportDiagnostic(AvsImportSeverity.Warning, line > 0 ? line : null, msg));

    private void ConfigureSettings(ClipNode root, SourceLoader? detectedLoader)
    {
        var info = root.Info;
        var s = _project.Settings;
        s.SourceLoader = detectedLoader ?? _options.DefaultLoader;
        s.Width = Math.Max(2, info.Width > 0 ? info.Width : 1920);
        s.Height = Math.Max(2, info.Height > 0 ? info.Height : 1080);
        s.Fps = info.Fps.IsValid ? info.Fps : Rational.Fps30;
        _projectFps = s.Fps;
        s.PixelType = info.PixelType;
        s.AudioRate = info.AudioRate > 0 ? info.AudioRate : 48000;
        s.AudioChannels = info.AudioChannels is 1 or 2 ? info.AudioChannels : 2;
        s.Resizer = DetectResizer(root) ?? "BilinearResize";
        s.Fit = DetectDefaultFit(root, s.Width, s.Height);
    }

    private static string? DetectResizer(ClipNode root)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<ClipNode>(ReferenceEqualityComparer.Instance);
        Visit(root);
        return counts.Count == 0 ? null : counts.OrderByDescending(kv => kv.Value).First().Key;

        void Visit(ClipNode? n)
        {
            if (n == null || !seen.Add(n)) return;
            if (n is ResizeNode rs)
            {
                string canonical = CanonicalResizer(rs.Resizer);
                counts[canonical] = counts.GetValueOrDefault(canonical) + 1;
            }
            foreach (var child in ChildrenOf(n)) Visit(child);
        }
    }

    private static string CanonicalResizer(string name) => name.ToLowerInvariant() switch
    {
        "bilinearresize" => "BilinearResize",
        "bicubicresize" => "BicubicResize",
        "lanczosresize" => "LanczosResize",
        "lanczos4resize" => "Lanczos4Resize",
        "spline16resize" => "Spline16Resize",
        "spline36resize" => "Spline36Resize",
        "spline64resize" => "Spline64Resize",
        "pointresize" => "PointResize",
        _ => "BilinearResize",
    };

    private static FitMode DetectDefaultFit(ClipNode root, int projW, int projH)
    {
        int stretchCount = 0, borderCount = 0;
        var seen = new HashSet<ClipNode>(ReferenceEqualityComparer.Instance);
        Visit(root);
        return stretchCount > 0 && borderCount == 0 ? FitMode.Stretch : FitMode.Fit;

        void Visit(ClipNode? n)
        {
            if (n == null || !seen.Add(n)) return;
            if (n is AddBordersNode) borderCount++;
            if (n is ResizeNode rs && rs.TargetWidth == projW && rs.TargetHeight == projH &&
                rs.Input.Info.Width > 0 && rs.Input.Info.Height > 0 &&
                (rs.Input.Info.Width != projW || rs.Input.Info.Height != projH))
            {
                double srcAspect = (double)rs.Input.Info.Width / rs.Input.Info.Height;
                double dstAspect = (double)projW / projH;
                if (Math.Abs(srcAspect - dstAspect) > 0.02) stretchCount++;
            }
            foreach (var child in ChildrenOf(n)) Visit(child);
        }
    }

    private static IEnumerable<ClipNode?> ChildrenOf(ClipNode n)
    {
        switch (n)
        {
            case TrimNode t: yield return t.Input; break;
            case AudioTrimNode at: yield return at.Input; break;
            case SpliceNode sp: foreach (var c in sp.Inputs) yield return c; break;
            case DissolveNode ds: foreach (var c in ds.Inputs) yield return c; break;
            case FadeNode fd: yield return fd.Input; break;
            case LoopNode lp: yield return lp.Input; break;
            case CropNode cr: yield return cr.Input; break;
            case ResizeNode rs: yield return rs.Input; break;
            case AddBordersNode ab: yield return ab.Input; break;
            case BlurNode bl: yield return bl.Input; break;
            case AmplifyNode am: yield return am.Input; break;
            case KillAudioNode ka: yield return ka.Input; break;
            case KillVideoNode kv: yield return kv.Input; break;
            case AudioDubNode ad: yield return ad.Video; yield return ad.Audio; break;
            case MixAudioNode mx: yield return mx.Clip1; yield return mx.Clip2; break;
            case FpsNode fp: yield return fp.Input; break;
            case OverlayNode ov: yield return ov.Base; yield return ov.Overlay; yield return ov.Mask; break;
            case SubtitleNode sub: yield return sub.Base; break;
            case ColorKeyMaskNode ck: yield return ck.Input; break;
            case ShowAlphaNode sa: yield return sa.Input; break;
            case TimedOverlayNode to: yield return to.Base; yield return to.OverlayClip; yield return to.MaskClip; break;
            case TimedTextNode tt: yield return tt.Base; break;
            case TimedAudioNode ta: yield return ta.Base; yield return ta.AudioClip; break;
            case GroupHintNode gh: yield return gh.Input; break;
            case UnknownFilterNode u: yield return u.Input; break;
        }
    }

    private MediaItem GetOrAddMedia(SourceNode src)
    {
        if (_mediaByPath.TryGetValue(src.FullPath, out var existing))
        {
            // Upgrade kind if audio was seen first and video later on the same file
            if (existing.Kind == MediaKind.Audio && src.Kind == MediaKind.Video)
                existing.Kind = MediaKind.Video;
            return existing;
        }

        var item = new MediaItem
        {
            Id = _project.NewId("m"),
            Path = src.FullPath,
            Kind = src.Kind,
            Info = src.ProbedInfo,
        };
        if (File.Exists(src.FullPath))
            item.CaptureFileStamp(src.FullPath);

        _project.Media.Add(item);
        _mediaByPath[src.FullPath] = item;
        return item;
    }

    // ---- Timeline construction -------------------------------------------------------

    private void PopulateTimeline(Timeline tl, ClipNode node, bool isRoot)
    {
        // 1. Peel outer fades & timed operations (inner-to-outer order preserves compositing order).
        var timedOverlays = new List<TimedOverlayNode>();
        var timedTexts = new List<TimedTextNode>();
        var timedAudio = new List<TimedAudioNode>();
        int extraLeadingBlanks = 0, extraLeadingColor = 0;
        int extraTrailingBlanks = 0, extraTrailingColor = 0;

        var cur = UnwrapHint(node);
        while (true)
        {
            if (cur is FadeNode fd)
            {
                if (fd.IsIn && tl.FadeInFrames == 0)
                {
                    tl.FadeInFrames = fd.Frames;
                    tl.FadeInColor = fd.Color;
                    if (fd.ExtraFrames > 0) { extraLeadingBlanks += fd.ExtraFrames; extraLeadingColor = fd.Color; }
                }
                if (fd.IsOut && tl.FadeOutFrames == 0)
                {
                    tl.FadeOutFrames = fd.Frames;
                    tl.FadeOutColor = fd.Color;
                    if (fd.ExtraFrames > 0) { extraTrailingBlanks += fd.ExtraFrames; extraTrailingColor = fd.Color; }
                }
                cur = UnwrapHint(fd.Input);
            }
            else if (cur is TimedOverlayNode to)
            {
                timedOverlays.Add(to);
                cur = UnwrapHint(to.Base);
            }
            else if (cur is TimedTextNode tt)
            {
                timedTexts.Add(tt);
                cur = UnwrapHint(tt.Base);
            }
            else if (cur is TimedAudioNode ta)
            {
                timedAudio.Add(ta);
                cur = UnwrapHint(ta.Base);
            }
            else
            {
                break;
            }
        }

        // Reverse so items applied earlier appear earlier (lower lanes / drawn first).
        timedOverlays.Reverse();
        timedTexts.Reverse();
        timedAudio.Reverse();

        // 2. Add leading extra blank frame(s) if FadeIn / FadeIn2 added frames.
        if (extraLeadingBlanks > 0)
        {
            tl.Main.Add(new Segment
            {
                Id = _project.NewId("s"),
                BlankColor = extraLeadingColor,
                In = 0,
                Out = extraLeadingBlanks - 1,
            });
        }

        // 3. Emit main-track segments (including dissolves).
        EmitMainTrack(tl, cur, extraAudio: timedAudio);

        // 4. Add trailing extra blank frame(s) if FadeOut / FadeOut2 added frames.
        if (extraTrailingBlanks > 0)
        {
            tl.Main.Add(new Segment
            {
                Id = _project.NewId("s"),
                BlankColor = extraTrailingColor,
                In = 0,
                Out = extraTrailingBlanks - 1,
            });
        }

        // 5. Shift timed items by extraLeadingBlanks if FadeIn(n) prepended a frame after them?
        //    No — fades were peeled *outside* timed items, so timed items were placed before FadeIn added a frame,
        //    meaning they start at Start + extraLeadingBlanks in the faded timeline.
        int leadShift = extraLeadingBlanks;

        // 6. Emit overlays (preserving z-order: later overlays never go below overlapping earlier ones).
        EmitOverlays(tl, timedOverlays, leadShift);

        // 7. Emit text items.
        EmitTexts(tl, timedTexts, leadShift);

        // 8. Emit audio clips.
        EmitAudioClips(tl, timedAudio, leadShift);
    }

    private static ClipNode UnwrapHint(ClipNode n) => n is GroupHintNode gh ? UnwrapHint(gh.Input) : n;

    private static string? GetHintName(ClipNode n) => n is GroupHintNode gh ? gh.Name : null;

    private void EmitMainTrack(Timeline tl, ClipNode node, List<TimedAudioNode> extraAudio)
    {
        var raw = UnwrapHint(node);
        if (raw is SpliceNode sp)
        {
            foreach (var child in sp.Inputs)
                EmitMainChild(tl, child, transitionOut: null, extraAudio);
            return;
        }

        if (raw is DissolveNode ds)
        {
            for (int i = 0; i < ds.Inputs.Count; i++)
            {
                Transition? tr = i + 1 < ds.Inputs.Count && ds.Overlap > 0
                    ? new Transition { Kind = TransitionKind.Dissolve, Frames = ds.Overlap, Color = 0 }
                    : null;
                EmitMainChild(tl, ds.Inputs[i], tr, extraAudio);
            }
            return;
        }

        EmitMainChild(tl, node, transitionOut: null, extraAudio);
    }

    private void EmitMainChild(Timeline tl, ClipNode child, Transition? transitionOut, List<TimedAudioNode> extraAudio)
    {
        string? hint = GetHintName(child);
        var raw = UnwrapHint(child);

        // If a Splice contains a Dissolve directly (e.g. dissolve(a,b,5) ++ dissolve(c,d,5)),
        // inline it unless it carries a scene-group hint (like `part1`) and grouping is enabled.
        if (raw is DissolveNode ds && (hint == null || !_options.CreateGroupsFromFunctions))
        {
            for (int i = 0; i < ds.Inputs.Count; i++)
            {
                Transition? tr = i + 1 < ds.Inputs.Count && ds.Overlap > 0
                    ? new Transition { Kind = TransitionKind.Dissolve, Frames = ds.Overlap, Color = 0 }
                    : (i + 1 == ds.Inputs.Count ? transitionOut : null);
                EmitMainChild(tl, ds.Inputs[i], tr, extraAudio);
            }
            return;
        }

        if (raw is SpliceNode sp && (hint == null || !_options.CreateGroupsFromFunctions))
        {
            for (int i = 0; i < sp.Inputs.Count; i++)
                EmitMainChild(tl, sp.Inputs[i], i + 1 == sp.Inputs.Count ? transitionOut : null, extraAudio);
            return;
        }

        // Try emitting as a direct leaf segment first (source / blank with optional trim/loop/crop/speed/volume).
        if (TryBuildLeafSegment(child, transitionOut, tl, extraAudio, out var leafSeg))
        {
            tl.Main.Add(leafSeg);
            return;
        }

        // Otherwise, this child is a composite (has overlays/text/audio/fades, or is a trimmed/looped sub-timeline,
        // or a named scene function) -> emit a Group!
        var groupSeg = BuildGroupSegment(child, hint, transitionOut);
        tl.Main.Add(groupSeg);
    }

    private Segment BuildGroupSegment(ClipNode node, string? hint, Transition? transitionOut)
    {
        int loops = 1;
        double volume = 1.0;
        int? trimIn = null, trimOut = null;

        var cur = node;
        while (true)
        {
            var raw = UnwrapHint(cur);
            if (hint == null) hint = GetHintName(cur);

            if (raw is LoopNode lp)
            {
                loops *= lp.Times;
                cur = lp.Input;
            }
            else if (raw is AmplifyNode am)
            {
                volume *= am.Factor;
                cur = am.Input;
            }
            else if (raw is KillAudioNode ka)
            {
                volume = 0.0;
                cur = ka.Input;
            }
            else if (raw is TrimNode tr && !IsSimpleLeaf(tr.Input))
            {
                // Trim applied to a whole composite (e.g. tabsetup().trim(0, 660) or scriptrun().trim(0, 1760))
                if (trimIn == null) { trimIn = tr.First; trimOut = tr.Last; }
                else { trimOut = Math.Min(trimOut!.Value, trimIn.Value + tr.Last); trimIn += tr.First; }
                cur = tr.Input;
            }
            else
            {
                break;
            }
        }

        var group = new Group { Id = _project.NewId("g") };
        _project.Groups.Add(group);
        PopulateTimeline(group.Content, cur, isRoot: false);

        int contentLen = Math.Max(1, group.Content.LayoutMain().Length);
        int gIn = trimIn.HasValue ? Math.Clamp(trimIn.Value, 0, contentLen - 1) : 0;
        int gOut = trimOut.HasValue ? Math.Clamp(trimOut.Value, gIn, contentLen - 1) : contentLen - 1;

        return new Segment
        {
            Id = _project.NewId("s"),
            GroupId = group.Id,
            In = gIn,
            Out = gOut,
            Loops = Math.Max(1, loops),
            Volume = volume,
            Label = FormatLabel(hint),
            TransitionOut = transitionOut,
        };
    }

    private static string? FormatLabel(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static bool IsSimpleLeaf(ClipNode node)
    {
        var cur = UnwrapHint(node);
        for (int d = 0; d < 20; d++)
        {
            switch (cur)
            {
                case SourceNode:
                case BlankNode:
                    return true;
                case AudioDubNode ad:
                    return UnwrapHint(ad.Video) is SourceNode && UnwrapHint(ad.Audio) is SourceNode;
                case TrimNode t: cur = UnwrapHint(t.Input); break;
                case LoopNode lp: cur = UnwrapHint(lp.Input); break;
                case CropNode cr: cur = UnwrapHint(cr.Input); break;
                case ResizeNode rs: cur = UnwrapHint(rs.Input); break;
                case AddBordersNode ab: cur = UnwrapHint(ab.Input); break;
                case AmplifyNode am: cur = UnwrapHint(am.Input); break;
                case KillAudioNode ka: cur = UnwrapHint(ka.Input); break;
                case FpsNode fp: cur = UnwrapHint(fp.Input); break;
                default:
                    return false;
            }
        }
        return false;
    }

    private bool TryBuildLeafSegment(
        ClipNode node,
        Transition? transitionOut,
        Timeline parentTimeline,
        List<TimedAudioNode> extraAudio,
        out Segment seg)
    {
        seg = null!;
        if (!IsSimpleLeaf(node)) return false;

        int loops = 1;
        double volume = 1.0;
        bool muted = false;
        CropRect? crop = null;
        FitMode? fitOverride = null;
        int? trimFirst = null, trimLast = null;
        var fpsOps = new List<FpsNode>();
        bool sawResizeToProject = false;
        bool sawAddBorders = false;

        var cur = UnwrapHint(node);
        while (true)
        {
            switch (cur)
            {
                case LoopNode lp:
                    loops *= lp.Times;
                    cur = UnwrapHint(lp.Input);
                    break;
                case AmplifyNode am:
                    volume *= am.Factor;
                    cur = UnwrapHint(am.Input);
                    break;
                case KillAudioNode ka:
                    muted = true;
                    cur = UnwrapHint(ka.Input);
                    break;
                case CropNode cr:
                    crop = crop == null
                        ? new CropRect { Left = cr.Left, Top = cr.Top, Right = cr.Right, Bottom = cr.Bottom }
                        : new CropRect { Left = crop.Left + cr.Left, Top = crop.Top + cr.Top, Right = crop.Right + cr.Right, Bottom = crop.Bottom + cr.Bottom };
                    cur = UnwrapHint(cr.Input);
                    break;
                case ResizeNode rs:
                    if (rs.TargetWidth == _project.Settings.Width && rs.TargetHeight == _project.Settings.Height)
                        sawResizeToProject = true;
                    cur = UnwrapHint(rs.Input);
                    break;
                case AddBordersNode ab:
                    sawAddBorders = true;
                    cur = UnwrapHint(ab.Input);
                    break;
                case FpsNode fp:
                    fpsOps.Add(fp);
                    cur = UnwrapHint(fp.Input);
                    break;
                case TrimNode tr:
                    if (trimFirst == null) { trimFirst = tr.First; trimLast = tr.Last; }
                    else { trimLast = Math.Min(trimLast!.Value, trimFirst.Value + tr.Last); trimFirst += tr.First; }
                    cur = UnwrapHint(tr.Input);
                    break;
                default:
                    goto DonePeeling;
            }
        }
    DonePeeling:

        // Blank clip leaf
        if (cur is BlankNode bl)
        {
            int len = trimFirst.HasValue ? Math.Max(1, trimLast!.Value - trimFirst.Value + 1) : Math.Max(1, bl.Info.FrameCount);
            seg = new Segment
            {
                Id = _project.NewId("s"),
                BlankColor = bl.Color,
                In = 0,
                Out = len - 1,
                Loops = Math.Max(1, loops),
                Volume = muted ? 0.0 : volume,
                TransitionOut = transitionOut,
            };
            return true;
        }

        // Source or paired AudioDub(Source, Source) leaf
        SourceNode? vidSrc = cur as SourceNode;
        SourceNode? sepAudSrc = null;
        if (cur is AudioDubNode ad && UnwrapHint(ad.Video) is SourceNode sv && UnwrapHint(ad.Audio) is SourceNode sa)
        {
            vidSrc = sv;
            sepAudSrc = sa;
        }
        if (vidSrc == null) return false;

        var media = GetOrAddMedia(vidSrc);
        MediaItem? sepAudMedia = sepAudSrc != null ? GetOrAddMedia(sepAudSrc) : null;

        // Compute speed & frame-index scaling from FPS operations (fpsOps is outer-to-inner; reverse to chronological).
        fpsOps.Reverse();
        double speed = 1.0;
        bool asyncAssumeFps = false;
        Rational nativeFps = vidSrc.NativeFps.IsValid ? vidSrc.NativeFps : _projectFps;

        if (vidSrc.Kind == MediaKind.Video)
        {
            if (fpsOps.Count >= 2 && fpsOps[0].Kind == FpsChangeKind.Assume && fpsOps[1].Kind != FpsChangeKind.Assume)
            {
                // AssumeFPS(f1).ChangeFPS(projectFps) -> speed = f1 / nativeFps
                double ratio = fpsOps[0].TargetFps.Value / nativeFps.Value;
                if (Math.Abs(ratio - 1.0) > 0.005) speed = Math.Round(ratio, 3);
            }
            else if (fpsOps.Count == 1 && fpsOps[0].Kind == FpsChangeKind.Assume)
            {
                if (vidSrc.Info.IsVfr)
                {
                    if (_reportedVfr.Add(vidSrc.FullPath))
                        Warn(fpsOps[0].Line, $"'{Path.GetFileName(vidSrc.FullPath)}' is VFR and used AssumeFPS({fpsOps[0].TargetFps}): AvsSplice loads VFR by timestamp at project FPS, so frame timing may differ.");
                }
                else if (Math.Abs(fpsOps[0].TargetFps.Value - nativeFps.Value) > 0.01)
                {
                    double ratio = fpsOps[0].TargetFps.Value / nativeFps.Value;
                    speed = Math.Round(ratio, 3);
                    asyncAssumeFps = !fpsOps[0].SyncAudio;
                }
            }
        }

        // Compute In/Out in project frames.
        int segIn = trimFirst ?? 0;
        int segOut = trimLast ?? Math.Max(0, vidSrc.Info.FrameCount - 1);

        // If native FPS differed from project FPS and the script used AssumeFPS (like crash.mp4 25fps -> 30fps),
        // rescale In/Out from native frame numbers to AvsSplice's timestamp-loaded project frames!
        int origTrimIn = segIn, origTrimOut = segOut;
        if (vidSrc.Kind == MediaKind.Video && !vidSrc.Info.IsVfr && Math.Abs(speed - 1.0) > 0.005 &&
            fpsOps.Count == 1 && fpsOps[0].Kind == FpsChangeKind.Assume)
        {
            double scale = _projectFps.Value / nativeFps.Value;
            segIn = (int)Math.Round(segIn * scale);
            segOut = Math.Max(segIn, (int)Math.Round(segOut * scale));
        }

        // Wire separate audio replacement (or split into independent AudioClip if video speed changed without sync_audio).
        if (sepAudMedia != null)
        {
            if (asyncAssumeFps && Math.Abs(speed - 1.0) > 0.005)
            {
                // Video sped up via AssumeFPS(sync_audio=false), while separate audio stayed at 1.0x!
                muted = true;
                int segStart = parentTimeline.LayoutMain().Length;
                int audLen = Math.Max(1, origTrimOut - origTrimIn + 1);
                var trimmedAud = new TrimNode(
                    sepAudSrc!.Info with { FrameCount = audLen, Fps = _projectFps },
                    sepAudSrc, origTrimIn, origTrimOut, cur.Line);
                extraAudio.Add(new TimedAudioNode(
                    cur.Info, cur, trimmedAud, segStart, audLen,
                    Volume: volume, MainVolume: 0.0, FadeIn: 0, FadeOut: 0, cur.Line));
            }
            else if (media.AudioReplacementId == null)
            {
                media.AudioReplacementId = sepAudMedia.Id;
            }
        }

        if (sawResizeToProject && !sawAddBorders && _project.Settings.Fit != FitMode.Stretch &&
            vidSrc.Info.Width > 0 && vidSrc.Info.Height > 0)
        {
            double srcAspect = (double)vidSrc.Info.Width / vidSrc.Info.Height;
            double dstAspect = (double)_project.Settings.Width / _project.Settings.Height;
            if (Math.Abs(srcAspect - dstAspect) > 0.02)
                fitOverride = FitMode.Stretch;
        }

        seg = new Segment
        {
            Id = _project.NewId("s"),
            MediaId = media.Id,
            In = Math.Max(0, segIn),
            Out = Math.Max(Math.Max(0, segIn), segOut),
            Loops = Math.Max(1, loops),
            Volume = muted ? 0.0 : volume,
            Speed = speed,
            Crop = crop is { IsEmpty: false } ? crop : null,
            Fit = fitOverride,
            TransitionOut = transitionOut,
        };
        return true;
    }

    // ---- Timed items & lane assignment -----------------------------------------------

    private void EmitOverlays(Timeline tl, List<TimedOverlayNode> overlays, int leadShift)
    {
        // Keep z-order: each overlay must be placed on a lane strictly above any earlier overlay it overlaps in time.
        var placed = new List<(int Start, int End, int Lane)>();

        foreach (var to in overlays)
        {
            int start = Math.Max(0, to.Start + leadShift);
            int length = Math.Max(1, to.Length);
            int end = start + length - 1;

            int minLane = 0;
            foreach (var p in placed)
            {
                if (start <= p.End && end >= p.Start)
                    minLane = Math.Max(minLane, p.Lane + 1);
            }

            string mediaId = "";
            int ovIn = 0;
            if (to.Kind == OverlayKind.Media && to.OverlayClip != null)
            {
                var src = ExtractOverlaySource(to.OverlayClip, out ovIn);
                if (src == null)
                {
                    Warn(to.Line, "Complex generated overlay clip cannot be represented natively and was skipped.");
                    continue;
                }
                mediaId = GetOrAddMedia(src).Id;
                if (src.Kind == MediaKind.Image) ovIn = 0;
            }

            string? maskMediaId = null;
            var maskKind = to.MaskKind;
            if (maskKind == OverlayMask.MaskClip && to.MaskClip != null)
            {
                var maskSrc = ExtractOverlaySource(to.MaskClip, out _);
                if (maskSrc != null)
                {
                    maskMediaId = GetOrAddMedia(maskSrc).Id;
                }
                else
                {
                    Warn(to.Line, "Generated mask clip for Overlay cannot be represented natively; using opaque overlay.");
                    maskKind = OverlayMask.None;
                }
            }

            var item = new OverlayItem
            {
                Id = _project.NewId("o"),
                Kind = to.Kind,
                MediaId = mediaId,
                In = Math.Max(0, ovIn),
                Start = start,
                Length = length,
                Lane = minLane,
                X = to.X,
                Y = to.Y,
                Width = to.Width,
                Height = to.Height,
                BoxColor = to.BoxColor,
                BlurStrength = Math.Clamp(to.BlurStrength, 2, 100),
                Opacity = Math.Clamp(to.Opacity, 0.0, 1.0),
                FadeIn = Math.Max(0, to.FadeIn),
                FadeOut = Math.Max(0, to.FadeOut),
                Mode = to.Mode,
                Mask = maskKind,
                KeyColor = to.KeyColor,
                KeyTolerance = Math.Clamp(to.KeyTolerance, 0, 255),
                MaskMediaId = maskMediaId,
            };

            if (to.Keyframes is { Count: > 0 })
            {
                foreach (var k in to.Keyframes)
                    item.Keyframes.Add(new OverlayKeyframe { Frame = k.Frame, X = k.X, Y = k.Y, Easing = k.Easing });
                Edits.NormalizeKeyframes(item);
            }

            tl.Overlays.Add(item);
            placed.Add((start, end, minLane));
        }
    }

    private static SourceNode? ExtractOverlaySource(ClipNode node, out int inFrame)
    {
        inFrame = 0;
        var cur = UnwrapHint(node);
        for (int d = 0; d < 20; d++)
        {
            switch (cur)
            {
                case SourceNode sn: return sn;
                case AudioDubNode ad when UnwrapHint(ad.Video) is SourceNode sv: return sv;
                case TrimNode tr:
                    inFrame += tr.First;
                    cur = UnwrapHint(tr.Input);
                    break;
                case CropNode cr: cur = UnwrapHint(cr.Input); break;
                case ResizeNode rs: cur = UnwrapHint(rs.Input); break;
                case AmplifyNode am: cur = UnwrapHint(am.Input); break;
                case KillAudioNode ka: cur = UnwrapHint(ka.Input); break;
                case FpsNode fp: cur = UnwrapHint(fp.Input); break;
                case FadeNode fd: cur = UnwrapHint(fd.Input); break;
                case LoopNode lp: cur = UnwrapHint(lp.Input); break;
                default: return null;
            }
        }
        return null;
    }

    private void EmitTexts(Timeline tl, List<TimedTextNode> texts, int leadShift)
    {
        var laneEnds = new List<int>();
        foreach (var tt in texts)
        {
            int start = Math.Max(0, tt.Start + leadShift);
            int length = Math.Max(1, tt.Length);
            int end = start + length - 1;
            int lane = PickNonOverlappingLane(laneEnds, start, end);

            var item = new TextItem
            {
                Id = _project.NewId("t"),
                Text = tt.Text,
                Start = start,
                Length = length,
                Lane = lane,
                Font = string.IsNullOrWhiteSpace(tt.Font) ? "Arial" : tt.Font,
                Size = Math.Max(1, tt.Size),
                Color = tt.Color & 0xFFFFFF,
                HaloColor = tt.HaloColor.HasValue ? tt.HaloColor.Value & 0xFFFFFF : null,
                Opacity = Math.Clamp(tt.Opacity, 0.0, 1.0),
                Bold = tt.Bold,
                Italic = tt.Italic,
                Align = Math.Clamp(tt.Align, 1, 9),
                X = tt.X,
                Y = tt.Y,
                FadeIn = Math.Max(0, tt.FadeIn),
                FadeOut = Math.Max(0, tt.FadeOut),
            };

            if (tt.Keyframes is { Count: > 0 })
            {
                foreach (var k in tt.Keyframes)
                    item.Keyframes.Add(new OverlayKeyframe { Frame = k.Frame, X = k.X, Y = k.Y, Easing = k.Easing });
                Edits.NormalizeKeyframes(item);
            }

            tl.Texts.Add(item);
        }
    }

    private void EmitAudioClips(Timeline tl, List<TimedAudioNode> audioNodes, int leadShift)
    {
        var laneEnds = new List<int>();
        foreach (var ta in audioNodes)
        {
            var src = ExtractAudioSource(ta.AudioClip, out int srcIn, out int? srcOut, out double volMul, out int fIn, out int fOut);
            if (src == null)
            {
                Warn(ta.Line, "Audio clip without a recognized source file was skipped.");
                continue;
            }

            var media = GetOrAddMedia(src);
            int start = Math.Max(0, ta.Start + leadShift);
            int inFrame = Math.Max(0, srcIn);
            int length = srcOut.HasValue ? Math.Max(1, srcOut.Value - inFrame + 1) : Math.Max(1, ta.Length);
            int outFrame = inFrame + length - 1;

            int lane = PickNonOverlappingLane(laneEnds, start, start + length - 1);

            tl.Audio.Add(new AudioClip
            {
                Id = _project.NewId("a"),
                MediaId = media.Id,
                Start = start,
                In = inFrame,
                Out = outFrame,
                Lane = lane,
                Volume = Math.Max(0, ta.Volume * volMul),
                MainVolume = Math.Max(0, ta.MainVolume),
                FadeIn = Math.Max(ta.FadeIn, fIn),
                FadeOut = Math.Max(ta.FadeOut, fOut),
            });
        }
    }

    private SourceNode? ExtractAudioSource(
        ClipNode node,
        out int inFrame,
        out int? outFrame,
        out double volMul,
        out int fadeIn,
        out int fadeOut)
    {
        inFrame = 0;
        outFrame = null;
        volMul = 1.0;
        fadeIn = 0;
        fadeOut = 0;

        var cur = UnwrapHint(node);
        for (int d = 0; d < 20; d++)
        {
            switch (cur)
            {
                case SourceNode sn: return sn;
                case AudioDubNode ad when UnwrapHint(ad.Audio) is SourceNode sa: return sa;
                case TrimNode tr:
                    if (outFrame == null) { inFrame = tr.First; outFrame = tr.Last; }
                    else { outFrame = Math.Min(outFrame.Value, inFrame + tr.Last); inFrame += tr.First; }
                    cur = UnwrapHint(tr.Input);
                    break;
                case AudioTrimNode at:
                    inFrame = Math.Max(0, _projectFps.FramesFor(at.StartSeconds));
                    outFrame = Math.Max(inFrame, _projectFps.FramesFor(at.EndSeconds) - 1);
                    cur = UnwrapHint(at.Input);
                    break;
                case AmplifyNode am:
                    volMul *= am.Factor;
                    cur = UnwrapHint(am.Input);
                    break;
                case FadeNode fd:
                    if (fd.IsIn && fadeIn == 0) fadeIn = fd.Frames;
                    if (fd.IsOut && fadeOut == 0) fadeOut = fd.Frames;
                    cur = UnwrapHint(fd.Input);
                    break;
                case KillVideoNode kv: cur = UnwrapHint(kv.Input); break;
                case CropNode cr: cur = UnwrapHint(cr.Input); break;
                case ResizeNode rs: cur = UnwrapHint(rs.Input); break;
                case FpsNode fp: cur = UnwrapHint(fp.Input); break;
                case LoopNode lp: cur = UnwrapHint(lp.Input); break;
                default: return null;
            }
        }
        return null;
    }

    private static int PickNonOverlappingLane(List<int> laneEnds, int start, int end)
    {
        for (int i = 0; i < laneEnds.Count; i++)
        {
            if (start > laneEnds[i])
            {
                laneEnds[i] = end;
                return i;
            }
        }
        laneEnds.Add(end);
        return laneEnds.Count - 1;
    }
}
