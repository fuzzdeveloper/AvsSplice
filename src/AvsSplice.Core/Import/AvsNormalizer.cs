// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.Core.Import;

internal sealed class AvsNormalizer
{
    private readonly Dictionary<ClipNode, ClipNode> _memo = new(ReferenceEqualityComparer.Instance);

    public ClipNode Normalize(ClipNode node)
    {
        if (_memo.TryGetValue(node, out var cached)) return cached;
        var result = NormalizeCore(node);
        _memo[node] = result;
        return result;
    }

    private ClipNode NormalizeCore(ClipNode node)
    {
        switch (node)
        {
            case UnknownFilterNode u:
                return u.Input != null ? Normalize(u.Input) : u;

            case GroupHintNode gh:
            {
                var inner = Normalize(gh.Input);
                return inner is GroupHintNode ? inner : gh with { Input = inner, Info = inner.Info };
            }

            case TrimNode t:
                return NormalizeTrim(t);

            case LoopNode lp:
                return NormalizeLoop(lp);

            case CropNode cr:
                return NormalizeCrop(cr);

            case ResizeNode rs:
                return rs with { Input = Normalize(rs.Input) };

            case AddBordersNode ab:
                return ab with { Input = Normalize(ab.Input) };

            case BlurNode bl:
                return bl with { Input = Normalize(bl.Input) };

            case AmplifyNode am:
            {
                var inp = Normalize(am.Input);
                if (Math.Abs(am.Factor - 1.0) < 1e-6) return inp;
                if (inp is AmplifyNode inner)
                    return inner with { Factor = inner.Factor * am.Factor };
                return am with { Input = inp };
            }

            case KillAudioNode ka:
            {
                var inp = Normalize(ka.Input);
                return inp is KillAudioNode ? inp : ka with { Input = inp };
            }

            case KillVideoNode kv:
                return kv with { Input = Normalize(kv.Input) };

            case FpsNode fp:
                return fp with { Input = Normalize(fp.Input) };

            case FadeNode fd:
                return fd with { Input = Normalize(fd.Input) };

            case SubtitleNode sub:
                return NormalizeSubtitle(sub);

            case OverlayNode ov:
                return NormalizeOverlay(ov);

            case AudioDubNode ad:
                return NormalizeAudioDub(ad);

            case MixAudioNode mx:
                return NormalizeMixAudio(mx);

            case DissolveNode ds:
                return ds with { Inputs = ds.Inputs.Select(Normalize).ToList() };

            case SpliceNode sp:
                return NormalizeSplice(sp);

            case TimedOverlayNode to:
                return to with
                {
                    Base = Normalize(to.Base),
                    OverlayClip = to.OverlayClip != null ? Normalize(to.OverlayClip) : null,
                    MaskClip = to.MaskClip != null ? Normalize(to.MaskClip) : null,
                };

            case TimedTextNode tt:
                return tt with { Base = Normalize(tt.Base) };

            case TimedAudioNode ta:
                return ta with { Base = Normalize(ta.Base), AudioClip = Normalize(ta.AudioClip) };

            default:
                return node;
        }
    }

    private static ClipNode StripHint(ClipNode n) => n is GroupHintNode g ? StripHint(g.Input) : n;

    private static bool SameClip(ClipNode a, ClipNode b)
    {
        a = StripHint(a);
        b = StripHint(b);
        if (ReferenceEquals(a, b)) return true;
        if (a is SourceNode sa && b is SourceNode sb)
            return string.Equals(sa.FullPath, sb.FullPath, StringComparison.OrdinalIgnoreCase) &&
                   sa.HasVideoTrack == sb.HasVideoTrack && sa.HasAudioTrack == sb.HasAudioTrack;
        if (a is AudioDubNode ad1 && b is AudioDubNode ad2)
            return SameClip(ad1.Video, ad2.Video) && SameClip(ad1.Audio, ad2.Audio);
        return false;
    }

    private ClipNode NormalizeTrim(TrimNode t)
    {
        var inp = Normalize(t.Input);
        int first = t.First;
        int last = t.Last;
        int count = Math.Max(1, last - first + 1);

        // Full-length no-op trim
        if (first == 0 && last == inp.Info.FrameCount - 1)
            return inp;

        // Collapse nested Trim(Trim(X, a, b), c, d) -> Trim(X, a+c, min(b, a+d))
        if (StripHint(inp) is TrimNode inner)
        {
            int newFirst = inner.First + first;
            int newLast = Math.Min(inner.Last, inner.First + last);
            if (newLast < newFirst) newLast = newFirst;
            return Normalize(new TrimNode(t.Info with { FrameCount = newLast - newFirst + 1 }, inner.Input, newFirst, newLast, t.Line));
        }

        // Push Trim through order-preserving, frame-count-preserving wrappers so nested trims fold!
        if (StripHint(inp) is AmplifyNode am)
            return am with { Input = Normalize(new TrimNode(t.Info, am.Input, first, last, t.Line)), Info = t.Info };

        if (StripHint(inp) is KillAudioNode ka)
            return ka with { Input = Normalize(new TrimNode(t.Info with { HasAudio = false, AudioRate = 0, AudioChannels = 0 }, ka.Input, first, last, t.Line)), Info = t.Info };

        if (StripHint(inp) is CropNode cr)
            return cr with { Input = Normalize(new TrimNode(cr.Input.Info with { FrameCount = count }, cr.Input, first, last, t.Line)), Info = t.Info };

        if (StripHint(inp) is ResizeNode rs)
            return rs with { Input = Normalize(new TrimNode(rs.Input.Info with { FrameCount = count }, rs.Input, first, last, t.Line)), Info = t.Info };

        if (StripHint(inp) is FpsNode { Kind: FpsChangeKind.Assume } fp)
            return fp with { Input = Normalize(new TrimNode(fp.Input.Info with { FrameCount = count }, fp.Input, first, last, t.Line)), Info = t.Info };

        return t with { Input = inp };
    }

    private ClipNode NormalizeLoop(LoopNode lp)
    {
        var inp = Normalize(lp.Input);
        if (lp.Times == 1) return inp;

        // If looping a strict subrange of inp, desugar into Trim + Loop(whole) + Trim
        if (lp.Start > 0 || lp.End < inp.Info.FrameCount - 1)
        {
            var parts = new List<ClipNode>();
            if (lp.Start > 0)
                parts.Add(Normalize(new TrimNode(inp.Info with { FrameCount = lp.Start }, inp, 0, lp.Start - 1, lp.Line)));
            int rangeLen = lp.End - lp.Start + 1;
            var mid = Normalize(new TrimNode(inp.Info with { FrameCount = rangeLen }, inp, lp.Start, lp.End, lp.Line));
            parts.Add(new LoopNode(mid.Info with { FrameCount = rangeLen * lp.Times }, mid, lp.Times, 0, rangeLen - 1, lp.Line));
            if (lp.End < inp.Info.FrameCount - 1)
            {
                int tailLen = inp.Info.FrameCount - 1 - lp.End;
                parts.Add(Normalize(new TrimNode(inp.Info with { FrameCount = tailLen }, inp, lp.End + 1, inp.Info.FrameCount - 1, lp.Line)));
            }
            return Normalize(new SpliceNode(lp.Info, parts, Aligned: true, lp.Line));
        }

        return lp with { Input = inp };
    }

    private ClipNode NormalizeCrop(CropNode cr)
    {
        var inp = Normalize(cr.Input);

        // Push Crop past TimedOverlay / TimedText / TimedAudio (e.g. BlurBox followed by Crop)
        if (inp is TimedOverlayNode to)
        {
            var croppedBase = Normalize(cr with { Input = to.Base, Info = cr.Info });
            var shiftedKeys = to.Keyframes?.Select(k => new OverlayKeyframe
            {
                Frame = k.Frame,
                X = k.X - cr.Left,
                Y = k.Y - cr.Top,
                Easing = k.Easing,
            }).ToList();
            return to with
            {
                Info = cr.Info,
                Base = croppedBase,
                X = to.X - cr.Left,
                Y = to.Y - cr.Top,
                Keyframes = shiftedKeys,
            };
        }

        if (inp is TimedTextNode tt)
        {
            var croppedBase = Normalize(cr with { Input = tt.Base, Info = cr.Info });
            return tt with
            {
                Info = cr.Info,
                Base = croppedBase,
                X = tt.X.HasValue ? tt.X.Value - cr.Left : null,
                Y = tt.Y.HasValue ? tt.Y.Value - cr.Top : null,
            };
        }

        if (inp is TimedAudioNode ta)
        {
            var croppedBase = Normalize(cr with { Input = ta.Base, Info = cr.Info });
            return ta with { Info = cr.Info, Base = croppedBase };
        }

        return cr with { Input = inp };
    }

    private ClipNode NormalizeSubtitle(SubtitleNode sub)
    {
        var baseClip = Normalize(sub.Base);
        int maxFrame = Math.Max(0, baseClip.Info.FrameCount - 1);
        int start = Math.Max(0, sub.FirstFrame);
        int end = Math.Max(start, Math.Min(sub.LastFrame, Math.Max(start, maxFrame)));
        int length = Math.Max(1, end - start + 1);
        return new TimedTextNode(
            sub.Info, baseClip, sub.Text, start, length,
            sub.Font, sub.Size, sub.TextColor, sub.HaloColor, sub.Opacity,
            sub.Bold, sub.Italic, sub.Align, sub.X, sub.Y,
            FadeIn: 0, FadeOut: 0, sub.Keyframes, sub.Line);
    }

    private ClipNode NormalizeOverlay(OverlayNode ov)
    {
        var baseClip = Normalize(ov.Base);
        var ovClip = Normalize(ov.Overlay);
        var maskClip = ov.Mask != null ? Normalize(ov.Mask) : null;

        // 1. Detect BlurBox / BlurBoxA idiom: Overlay(V, Resize(...Blur(...Resize(V)...)), x, y)
        if (maskClip == null && TryDetectBlurBox(baseClip, ovClip, out int blurStrength))
        {
            return new TimedOverlayNode(
                ov.Info, baseClip, OverlayKind.Blur, null, null, OverlayMask.None,
                0x00FF00, 100, Start: 0, Length: baseClip.Info.FrameCount,
                ov.X, ov.Y, ovClip.Info.Width, ovClip.Info.Height,
                BoxColor: 0, BlurStrength: blurStrength,
                ov.Opacity, FadeIn: 0, FadeOut: 0, ov.Mode, ov.Keyframes, ov.Line);
        }

        // 2. Solid-colour BlankClip overlay -> OverlayKind.Box
        if (StripHint(ovClip) is BlankNode blank && maskClip == null)
        {
            return new TimedOverlayNode(
                ov.Info, baseClip, OverlayKind.Box, null, null, OverlayMask.None,
                0x00FF00, 100, Start: 0, Length: baseClip.Info.FrameCount,
                ov.X, ov.Y, blank.Info.Width, blank.Info.Height,
                BoxColor: blank.Color, BlurStrength: 8,
                ov.Opacity, FadeIn: 0, FadeOut: 0, ov.Mode, ov.Keyframes, ov.Line);
        }

        // 3. Extract optional explicit Resize on media overlay
        int? width = null, height = null;
        var effectiveOv = ovClip;
        if (StripHint(effectiveOv) is ResizeNode rs)
        {
            if (rs.TargetWidth != rs.Input.Info.Width || rs.TargetHeight != rs.Input.Info.Height)
            {
                width = rs.TargetWidth;
                height = rs.TargetHeight;
            }
            effectiveOv = rs.Input;
        }

        // 4. Analyze mask clip for Alpha / ColorKey / Fades / MaskClip
        var maskKind = OverlayMask.None;
        int keyColor = 0x00FF00;
        int keyTol = 100;
        int fadeIn = 0, fadeOut = 0;
        ClipNode? maskMedia = null;

        if (maskClip != null)
        {
            var m = ExtractFades(maskClip, ref fadeIn, ref fadeOut);
            m = StripHint(m);

            if (m is ShowAlphaNode sa)
            {
                var saInner = StripHint(sa.Input);
                if (saInner is ColorKeyMaskNode ck)
                {
                    maskKind = OverlayMask.ColorKey;
                    keyColor = ck.KeyColor;
                    keyTol = ck.Tolerance;
                }
                else
                {
                    maskKind = OverlayMask.Alpha;
                }
            }
            else if (m is BlankNode)
            {
                // White blank mask faded in/out -> standard fade on opaque overlay
                maskKind = OverlayMask.None;
            }
            else
            {
                maskKind = OverlayMask.MaskClip;
                maskMedia = m;
            }
        }

        // Also check fades on the overlay clip itself (when no mask fades were present)
        if (fadeIn == 0 && fadeOut == 0)
            effectiveOv = ExtractFades(effectiveOv, ref fadeIn, ref fadeOut);

        return new TimedOverlayNode(
            ov.Info, baseClip, OverlayKind.Media, effectiveOv, maskMedia, maskKind,
            keyColor, keyTol, Start: 0, Length: baseClip.Info.FrameCount,
            ov.X, ov.Y, width, height,
            BoxColor: 0, BlurStrength: 8,
            ov.Opacity, fadeIn, fadeOut, ov.Mode, ov.Keyframes, ov.Line);
    }

    private static bool TryDetectBlurBox(ClipNode baseClip, ClipNode ovClip, out int strength)
    {
        strength = 8;
        bool sawBlur = false;
        int minWidth = ovClip.Info.Width;
        int sourceRefWidth = ovClip.Info.Width;
        ClipNode? cur = StripHint(ovClip);

        for (int depth = 0; depth < 12 && cur != null; depth++)
        {
            if (SameClip(cur, baseClip))
            {
                if (!sawBlur) return false;
                if (minWidth > 0 && sourceRefWidth > minWidth)
                    strength = Math.Clamp((int)Math.Round(2.0 * sourceRefWidth / minWidth), 2, 100);
                return true;
            }

            switch (cur)
            {
                case BlurNode bl:
                    sawBlur = true;
                    cur = StripHint(bl.Input);
                    break;
                case ResizeNode rs:
                    if (rs.TargetWidth < minWidth)
                    {
                        minWidth = rs.TargetWidth;
                        sourceRefWidth = rs.SrcWidth.HasValue ? (int)Math.Round(rs.SrcWidth.Value) : rs.Input.Info.Width;
                    }
                    cur = StripHint(rs.Input);
                    break;
                case CropNode cr:
                    cur = StripHint(cr.Input);
                    break;
                case KillAudioNode ka:
                    cur = StripHint(ka.Input);
                    break;
                default:
                    return false;
            }
        }
        return false;
    }

    private static ClipNode ExtractFades(ClipNode node, ref int fadeIn, ref int fadeOut)
    {
        var cur = StripHint(node);
        while (cur is FadeNode fd)
        {
            if (fd.IsIn && fadeIn == 0) fadeIn = fd.Frames;
            if (fd.IsOut && fadeOut == 0) fadeOut = fd.Frames;
            cur = StripHint(fd.Input);
        }
        return cur;
    }

    private ClipNode NormalizeAudioDub(AudioDubNode ad)
    {
        var v = Normalize(ad.Video);
        var a = Normalize(ad.Audio);

        // 1. Same-file video + audio pair: AudioDub(FFVideoSource("x"), FFAudioSource("x"))
        if (StripHint(v) is SourceNode sv && sv.HasVideoTrack &&
            UnwrapAudioHousekeeping(a) is SourceNode sa && sa.HasAudioTrack &&
            string.Equals(sv.FullPath, sa.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            return sv with
            {
                HasAudioTrack = true,
                Info = sv.Info with
                {
                    HasAudio = true,
                    AudioRate = sa.Info.AudioRate > 0 ? sa.Info.AudioRate : sv.Info.AudioRate,
                    AudioChannels = sa.Info.AudioChannels > 0 ? sa.Info.AudioChannels : sv.Info.AudioChannels,
                },
            };
        }

        // 2. AudioDub(v, KillVideo(BlankClip)) -> silent audio (mute)
        if (IsSilentBlank(a))
        {
            return v.Info.HasAudio
                ? new AmplifyNode(v.Info with { HasAudio = true }, v, 0.0, ad.Line)
                : v;
        }

        // 3. putInsert pattern: AudioDub(TimedOps(KillAudio(X)), KillVideo(X)) -> restore X!
        if (StripHint(a) is KillVideoNode kv && TryRestoreKilledAudio(v, kv.Input, out var restored))
            return restored;

        // 4. AudioDub(KillAudio(X), MixAudio(KillVideo(X), A, f1, f2)) -> TimedAudioNode(X, A, f1, f2)!
        if (StripHint(v) is KillAudioNode ka && StripHint(a) is MixAudioNode mx)
        {
            if (StripHint(mx.Clip1) is KillVideoNode kv1 && SameClip(ka.Input, kv1.Input))
            {
                return MakeTimedAudio(ka.Input, mx.Clip2, 0, ka.Input.Info.FrameCount, mx.Factor2, mx.Factor1, ad.Line);
            }
            if (StripHint(mx.Clip2) is KillVideoNode kv2 && SameClip(ka.Input, kv2.Input))
            {
                return MakeTimedAudio(ka.Input, mx.Clip1, 0, ka.Input.Info.FrameCount, mx.Factor1, mx.Factor2, ad.Line);
            }
        }

        // 5. Raw video source + raw separate audio source (e.g. crash.mp4 + crash.m4a, aoe2 + aud.m4a, BeamNG.avi + .wav)
        //    Keep as AudioDubNode so Trim/AssumeFPS apply to the pair cleanly and Builder can set AudioReplacementId!
        if (StripHint(v) is SourceNode && UnwrapAudioHousekeeping(a) is SourceNode)
            return ReferenceEquals(v, ad.Video) && ReferenceEquals(a, ad.Audio) ? ad : ad with { Video = v, Audio = a };

        // 6. General AudioDub over a clip/composite -> TimedAudioNode with MainVolume = 0
        return MakeTimedAudio(v, a, 0, v.Info.FrameCount, volume: 1.0, mainVolume: 0.0, ad.Line);
    }

    private ClipNode NormalizeMixAudio(MixAudioNode mx)
    {
        var c1 = Normalize(mx.Clip1);
        var c2 = Normalize(mx.Clip2);
        // Only lift video-bearing MixAudio (audio-only MixAudio inside AudioDub is handled by NormalizeAudioDub).
        if (c1.Info.HasVideo)
            return MakeTimedAudio(c1, c2, 0, c1.Info.FrameCount, volume: mx.Factor2, mainVolume: mx.Factor1, mx.Line);
        return mx with { Clip1 = c1, Clip2 = c2 };
    }

    private static TimedAudioNode MakeTimedAudio(ClipNode baseClip, ClipNode audioClip, int start, int baseFrames, double volume, double mainVolume, int line)
    {
        int fadeIn = 0, fadeOut = 0;
        var unwrapped = ExtractFades(audioClip, ref fadeIn, ref fadeOut);
        if (StripHint(unwrapped) is AmplifyNode am)
        {
            volume *= am.Factor;
            unwrapped = am.Input;
        }
        int audioFrames = baseFrames;
        if (baseClip.Info.Fps.IsValid && unwrapped.Info.DurationSeconds > 0)
        {
            int est = Math.Max(1, baseClip.Info.Fps.FramesFor(unwrapped.Info.DurationSeconds));
            audioFrames = Math.Min(baseFrames, est);
        }
        return new TimedAudioNode(
            baseClip.Info, baseClip, unwrapped, start, Math.Max(1, audioFrames),
            volume, mainVolume, fadeIn, fadeOut, line);
    }

    private static ClipNode UnwrapAudioHousekeeping(ClipNode n)
    {
        var cur = StripHint(n);
        while (true)
        {
            if (cur is KillVideoNode kv) cur = StripHint(kv.Input);
            else break;
        }
        return cur;
    }

    private static bool IsSilentBlank(ClipNode n)
    {
        var cur = UnwrapAudioHousekeeping(n);
        return cur is BlankNode;
    }

    private static bool TryRestoreKilledAudio(ClipNode node, ClipNode origClip, out ClipNode restored)
    {
        if (StripHint(node) is KillAudioNode ka && SameClip(ka.Input, origClip))
        {
            restored = origClip;
            return true;
        }
        if (node is TimedOverlayNode to && TryRestoreKilledAudio(to.Base, origClip, out var rb))
        {
            restored = to with { Base = rb, Info = rb.Info };
            return true;
        }
        if (node is TimedTextNode tt && TryRestoreKilledAudio(tt.Base, origClip, out var rbt))
        {
            restored = tt with { Base = rbt, Info = rbt.Info };
            return true;
        }
        restored = node;
        return false;
    }

    // ---- Splice normalization (split-modify-splice & fade-ramp collapse) -------------

    private ClipNode NormalizeSplice(SpliceNode sp)
    {
        var items = new List<ClipNode>();
        foreach (var raw in sp.Inputs)
        {
            var n = Normalize(raw);
            if (n is SpliceNode nested) items.AddRange(nested.Inputs);
            else items.Add(n);
        }

        // Pass 1: Collapse manual frame-by-frame opacity ramp overlay splices (BeamNG / putInsert).
        items = CollapseOpacityRampOverlays(items, sp.Line);

        // Pass 2: Collapse split-modify-splice patterns iteratively (handles chained overlayTime / audiodubTime / mixaudioTime).
        bool changed = true;
        while (changed && items.Count >= 2)
        {
            changed = false;
            // Try 3-part windows first: [Trim(X, 0, s-1), Ops(Trim(X, s, e)), Trim(X, e+1, end)]
            for (int i = 0; i + 2 < items.Count; i++)
            {
                if (TryCollapse3PartSplit(items[i], items[i + 1], items[i + 2], out var collapsed))
                {
                    items.RemoveRange(i, 3);
                    items.Insert(i, collapsed);
                    changed = true;
                    break;
                }
            }
            if (changed) continue;

            // Try 2-part windows: [Trim(X, 0, s-1), Ops(Trim(X, s, end))] or [Ops(Trim(X, 0, e)), Trim(X, e+1, end)]
            for (int i = 0; i + 1 < items.Count; i++)
            {
                if (TryCollapse2PartSplit(items[i], items[i + 1], out var collapsed))
                {
                    items.RemoveRange(i, 2);
                    items.Insert(i, collapsed);
                    changed = true;
                    break;
                }
            }
        }

        if (items.Count == 1) return items[0];
        return sp with { Inputs = items };
    }

    private static List<ClipNode> CollapseOpacityRampOverlays(List<ClipNode> items, int line)
    {
        var result = new List<ClipNode>();
        int i = 0;
        while (i < items.Count)
        {
            if (items[i] is not TimedOverlayNode firstOv || firstOv.Kind != OverlayKind.Media ||
                StripHint(firstOv.Base) is not TrimNode firstTrim)
            {
                result.Add(items[i++]);
                continue;
            }

            // Collect contiguous run of TimedOverlayNodes over consecutive trims of the same base clip & same overlay source.
            int j = i + 1;
            int prevEnd = firstTrim.Last;
            var baseTarget = firstTrim.Input;
            var firstSrc = FindPrimarySource(firstOv.OverlayClip);
            while (j < items.Count &&
                   items[j] is TimedOverlayNode nextOv &&
                   nextOv.Kind == firstOv.Kind &&
                   nextOv.Mode == firstOv.Mode &&
                   nextOv.X == firstOv.X && nextOv.Y == firstOv.Y &&
                   StripHint(nextOv.Base) is TrimNode nextTrim &&
                   SameClip(nextTrim.Input, baseTarget) &&
                   nextTrim.First == prevEnd + 1 &&
                   SamePrimarySource(firstSrc, FindPrimarySource(nextOv.OverlayClip)))
            {
                prevEnd = nextTrim.Last;
                j++;
            }

            int runLen = j - i;
            if (runLen >= 3)
            {
                var run = items.GetRange(i, runLen).Cast<TimedOverlayNode>().ToList();
                double peak = run.Max(r => r.Opacity);
                int fadeIn = 0, fadeOut = 0;
                int k = 0;
                while (k < run.Count && run[k].Opacity < peak - 0.001) { fadeIn += run[k].Info.FrameCount; k++; }
                int m = run.Count - 1;
                while (m >= k && run[m].Opacity < peak - 0.001) { fadeOut += run[m].Info.FrameCount; m--; }

                int totalLen = prevEnd - firstTrim.First + 1;
                var mergedBase = new TrimNode(baseTarget.Info with { FrameCount = totalLen }, baseTarget, firstTrim.First, prevEnd, line);
                // Keep the original overlay clip starting at the first slice's In point (unwrapping per-slice trim if possible).
                var mergedOvClip = UnwrapSliceTrim(firstOv.OverlayClip);
                var merged = firstOv with
                {
                    Info = mergedBase.Info,
                    Base = mergedBase,
                    OverlayClip = mergedOvClip,
                    Start = 0,
                    Length = totalLen,
                    Opacity = peak,
                    FadeIn = fadeIn,
                    FadeOut = fadeOut,
                };
                result.Add(merged);
                i = j;
            }
            else
            {
                result.Add(items[i++]);
            }
        }
        return result;
    }

    private static SourceNode? FindPrimarySource(ClipNode? node)
    {
        var cur = node != null ? StripHint(node) : null;
        for (int d = 0; d < 12 && cur != null; d++)
        {
            if (cur is SourceNode sn) return sn;
            cur = cur switch
            {
                TrimNode t => StripHint(t.Input),
                CropNode c => StripHint(c.Input),
                ResizeNode r => StripHint(r.Input),
                AmplifyNode a => StripHint(a.Input),
                KillAudioNode k => StripHint(k.Input),
                FpsNode f => StripHint(f.Input),
                FadeNode fd => StripHint(fd.Input),
                _ => null,
            };
        }
        return null;
    }

    private static bool SamePrimarySource(SourceNode? a, SourceNode? b) =>
        a != null && b != null && string.Equals(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase);

    private static ClipNode? UnwrapSliceTrim(ClipNode? ovClip)
    {
        if (ovClip == null) return null;
        var s = StripHint(ovClip);
        if (s is TrimNode t && t.First == 0) return t.Input;
        return ovClip;
    }

    private static bool TryCollapse3PartSplit(ClipNode r1, ClipNode r2, ClipNode r3, out ClipNode collapsed)
    {
        collapsed = r1;
        if (StripHint(r1) is not TrimNode t1) return false;
        if (StripHint(r3) is not TrimNode t3) return false;
        if (!SameClip(t1.Input, t3.Input)) return false;

        var ops = new List<ClipNode>();
        var innerBase = PeelTimedOps(r2, ops);
        if (ops.Count == 0 || StripHint(innerBase) is not TrimNode t2) return false;
        if (!SameClip(t1.Input, t2.Input)) return false;

        // Any contiguous [a..s-1], Ops([s..e]), [e+1..b] (or minor 1-frame overlap t3.First == e)
        // collapses onto Trim(X, a, b) (or X itself if full range).
        var x = t1.Input;
        int a = t1.First;
        int s = t2.First;
        int e = t2.Last;
        int b = t3.Last;
        if (t1.Last != s - 1) return false;
        if (t3.First < e || t3.First > e + 1) return false;

        ClipNode span = (a == 0 && b >= x.Info.FrameCount - 1)
            ? x
            : new TrimNode(x.Info with { FrameCount = Math.Max(1, b - a + 1) }, x, a, b, t1.Line);

        collapsed = ReattachOps(span, ops, offset: s - a, maxSliceLen: e - s + 1);
        return true;
    }

    private static bool TryCollapse2PartSplit(ClipNode a, ClipNode b, out ClipNode collapsed)
    {
        collapsed = a;

        // Pattern A: [Trim(X, first..s-1), Ops(Trim(X, s..last))]
        if (StripHint(a) is TrimNode t1)
        {
            var ops = new List<ClipNode>();
            var inner = PeelTimedOps(b, ops);
            if (ops.Count > 0 && StripHint(inner) is TrimNode t2 && SameClip(t1.Input, t2.Input))
            {
                var x = t1.Input;
                int s = t2.First;
                if (t1.Last == s - 1)
                {
                    ClipNode span = (t1.First == 0 && t2.Last >= x.Info.FrameCount - 1)
                        ? x
                        : new TrimNode(x.Info with { FrameCount = Math.Max(1, t2.Last - t1.First + 1) }, x, t1.First, t2.Last, t1.Line);
                    collapsed = ReattachOps(span, ops, offset: s - t1.First, maxSliceLen: t2.Last - s + 1);
                    return true;
                }
            }
        }

        // Pattern B: [Ops(Trim(X, first..e)), Trim(X, e+1..last)]
        if (StripHint(b) is TrimNode t3)
        {
            var ops = new List<ClipNode>();
            var inner = PeelTimedOps(a, ops);
            if (ops.Count > 0 && StripHint(inner) is TrimNode t2 && SameClip(t3.Input, t2.Input))
            {
                var x = t3.Input;
                int e = t2.Last;
                if (t3.First >= e && t3.First <= e + 1)
                {
                    ClipNode span = (t2.First == 0 && t3.Last >= x.Info.FrameCount - 1)
                        ? x
                        : new TrimNode(x.Info with { FrameCount = Math.Max(1, t3.Last - t2.First + 1) }, x, t2.First, t3.Last, t2.Line);
                    collapsed = ReattachOps(span, ops, offset: 0, maxSliceLen: e - t2.First + 1);
                    return true;
                }
            }
        }

        return false;
    }

    private static ClipNode PeelTimedOps(ClipNode node, List<ClipNode> ops)
    {
        var cur = StripHint(node);
        while (true)
        {
            switch (cur)
            {
                case TimedOverlayNode to:
                    ops.Add(to);
                    cur = StripHint(to.Base);
                    break;
                case TimedTextNode tt:
                    ops.Add(tt);
                    cur = StripHint(tt.Base);
                    break;
                case TimedAudioNode ta:
                    ops.Add(ta);
                    cur = StripHint(ta.Base);
                    break;
                default:
                    return cur;
            }
        }
    }

    private static ClipNode ReattachOps(ClipNode baseClip, List<ClipNode> opsOuterToInner, int offset, int maxSliceLen)
    {
        var cur = baseClip;
        for (int i = opsOuterToInner.Count - 1; i >= 0; i--)
        {
            switch (opsOuterToInner[i])
            {
                case TimedOverlayNode to:
                    cur = to with
                    {
                        Info = baseClip.Info,
                        Base = cur,
                        Start = to.Start + offset,
                        Length = Math.Min(to.Length, maxSliceLen),
                    };
                    break;
                case TimedTextNode tt:
                    cur = tt with
                    {
                        Info = baseClip.Info,
                        Base = cur,
                        Start = tt.Start + offset,
                        Length = Math.Min(tt.Length, maxSliceLen),
                    };
                    break;
                case TimedAudioNode ta:
                    cur = ta with
                    {
                        Info = baseClip.Info,
                        Base = cur,
                        Start = ta.Start + offset,
                        Length = Math.Min(ta.Length, maxSliceLen),
                    };
                    break;
            }
        }
        return cur;
    }
}
