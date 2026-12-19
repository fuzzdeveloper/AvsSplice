// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.IO;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Import;

internal enum AvsValKind { Undefined, Int, Float, String, Bool, Clip, Array, Func }

internal sealed class AvsValue
{
    public static readonly AvsValue Undefined = new(AvsValKind.Undefined);

    public AvsValKind Kind { get; }
    public long IntVal { get; }
    public double FloatVal { get; }
    public string StrVal { get; } = "";
    public bool BoolVal { get; }
    public ClipNode? ClipVal { get; }
    public IReadOnlyList<AvsValue>? ArrayVal { get; }
    public AvsUserFunc? FuncVal { get; }

    private AvsValue(AvsValKind kind) => Kind = kind;
    public AvsValue(long v) { Kind = AvsValKind.Int; IntVal = v; FloatVal = v; }
    public AvsValue(double v) { Kind = AvsValKind.Float; FloatVal = v; IntVal = (long)v; }
    public AvsValue(string v) { Kind = AvsValKind.String; StrVal = v; }
    public AvsValue(bool v) { Kind = AvsValKind.Bool; BoolVal = v; }
    public AvsValue(ClipNode v) { Kind = AvsValKind.Clip; ClipVal = v; }
    public AvsValue(IReadOnlyList<AvsValue> v) { Kind = AvsValKind.Array; ArrayVal = v; }
    public AvsValue(AvsUserFunc v) { Kind = AvsValKind.Func; FuncVal = v; }

    public bool IsDefined => Kind != AvsValKind.Undefined;
    public bool IsNumber => Kind is AvsValKind.Int or AvsValKind.Float;
    public bool IsClip => Kind == AvsValKind.Clip;

    public int AsInt(int fallback = 0) => Kind switch
    {
        AvsValKind.Int => (int)IntVal,
        AvsValKind.Float => (int)FloatVal,
        AvsValKind.Bool => BoolVal ? 1 : 0,
        _ => fallback,
    };

    public long AsLong(long fallback = 0) => Kind switch
    {
        AvsValKind.Int => IntVal,
        AvsValKind.Float => (long)FloatVal,
        AvsValKind.Bool => BoolVal ? 1 : 0,
        _ => fallback,
    };

    public double AsDouble(double fallback = 0) => Kind switch
    {
        AvsValKind.Int => IntVal,
        AvsValKind.Float => FloatVal,
        AvsValKind.Bool => BoolVal ? 1.0 : 0.0,
        _ => fallback,
    };

    public bool AsBool(bool fallback = false) => Kind switch
    {
        AvsValKind.Bool => BoolVal,
        AvsValKind.Int => IntVal != 0,
        AvsValKind.Float => FloatVal != 0,
        _ => fallback,
    };

    public string AsString(string fallback = "") => Kind switch
    {
        AvsValKind.String => StrVal,
        AvsValKind.Int => IntVal.ToString(CultureInfo.InvariantCulture),
        AvsValKind.Float => FloatVal.ToString(CultureInfo.InvariantCulture),
        AvsValKind.Bool => BoolVal ? "true" : "false",
        _ => fallback,
    };
}

internal sealed class AvsUserFunc(
    string name,
    IReadOnlyList<AvsParam> parms,
    IReadOnlyList<AvsStmt> body,
    Dictionary<string, AvsValue>? captures = null)
{
    public string Name { get; } = name;
    public IReadOnlyList<AvsParam> Params { get; } = parms;
    public IReadOnlyList<AvsStmt> Body { get; } = body;
    public Dictionary<string, AvsValue>? Captures { get; } = captures;
}

internal sealed class AvsRuntimeException(string message, int line)
    : Exception(line > 0 ? $"Line {line}: {message}" : message)
{
    public int Line { get; } = line;
}

internal sealed class AvsInterpreter
{
    private const int MaxCallDepth = 128;
    private const int MaxLoopIterations = 10_000;

    private sealed class ReturnSignal(AvsValue value) : Exception { public AvsValue Value { get; } = value; }
    private sealed class BreakSignal : Exception;
    private sealed class ContinueSignal : Exception;

    private readonly Dictionary<string, AvsValue> _globals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<Dictionary<string, AvsValue>> _locals = new();
    private readonly Dictionary<string, AvsUserFunc> _functions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<string> _dirStack = new();
    private readonly Func<string, MediaInfo?> _probeMedia;
    private readonly Dictionary<string, MediaInfo?> _probeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedMissing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedUnknown = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AvsImportDiagnostic> _diagnostics = [];
    private int _callDepth;

    public IReadOnlyList<AvsImportDiagnostic> Diagnostics => _diagnostics;
    public SourceLoader? DetectedLoader { get; private set; }

    public AvsInterpreter(string baseDirectory, Func<string, MediaInfo?> probeMedia)
    {
        _probeMedia = probeMedia;
        _dirStack.Push(string.IsNullOrWhiteSpace(baseDirectory) ? Directory.GetCurrentDirectory() : Path.GetFullPath(baseDirectory));
    }

    public ClipNode Execute(string scriptText)
    {
        var stmts = AvsParser.Parse(scriptText);
        RegisterFunctions(stmts);
        var val = ExecBlock(stmts, isRoot: true);
        if (val.IsClip) return val.ClipVal!;
        var last = GetVar("last");
        if (last.IsClip) return last.ClipVal!;
        throw new AvsRuntimeException("Script did not return a video clip.", 0);
    }

    private void RegisterFunctions(IReadOnlyList<AvsStmt> stmts)
    {
        foreach (var stmt in stmts)
        {
            if (stmt is AvsFuncDeclStmt fn)
                _functions[fn.Name] = new AvsUserFunc(fn.Name, fn.Params, fn.Body);
        }
    }

    private void Warn(int line, string msg) =>
        _diagnostics.Add(new AvsImportDiagnostic(AvsImportSeverity.Warning, line > 0 ? line : null, msg));

    private void Info(int line, string msg) =>
        _diagnostics.Add(new AvsImportDiagnostic(AvsImportSeverity.Info, line > 0 ? line : null, msg));

    private Dictionary<string, AvsValue> CurrentScope => _locals.Count > 0 ? _locals.Peek() : _globals;

    private AvsValue GetVar(string name)
    {
        if (_locals.Count > 0 && _locals.Peek().TryGetValue(name, out var lv)) return lv;
        if (_globals.TryGetValue(name, out var gv)) return gv;
        return AvsValue.Undefined;
    }

    private bool HasVar(string name) =>
        (_locals.Count > 0 && _locals.Peek().ContainsKey(name)) || _globals.ContainsKey(name);

    private void SetVar(string name, AvsValue value, bool isGlobal = false)
    {
        if (isGlobal || _locals.Count == 0) _globals[name] = value;
        else _locals.Peek()[name] = value;
    }

    private AvsValue ExecBlock(IReadOnlyList<AvsStmt> stmts, bool isRoot = false)
    {
        AvsValue lastValue = AvsValue.Undefined;
        foreach (var stmt in stmts)
        {
            switch (stmt)
            {
                case AvsFuncDeclStmt fn:
                    _functions[fn.Name] = new AvsUserFunc(fn.Name, fn.Params, fn.Body);
                    break;
                case AvsReturnStmt ret:
                    var rv = ret.Value != null ? Eval(ret.Value) : GetVar("last");
                    if (isRoot) return rv;
                    throw new ReturnSignal(rv);
                case AvsExprStmt es:
                    var v = Eval(es.Expr);
                    if (es.Expr is not AvsAssignExpr && v.IsClip)
                        SetVar("last", v);
                    lastValue = v;
                    break;
                case AvsIfStmt ifs:
                    if (Eval(ifs.Condition).AsBool())
                        lastValue = ExecBlock(ifs.ThenBody);
                    else if (ifs.ElseBody != null)
                        lastValue = ExecBlock(ifs.ElseBody);
                    break;
                case AvsForStmt fors:
                {
                    long start = Eval(fors.Start).AsLong();
                    long limit = Eval(fors.Limit).AsLong();
                    long step = fors.Step != null ? Eval(fors.Step).AsLong(1) : 1;
                    if (step == 0) throw new AvsRuntimeException("for loop step cannot be zero.", fors.Line);
                    int iters = 0;
                    for (long i = start; step > 0 ? i <= limit : i >= limit; i += step)
                    {
                        if (++iters > MaxLoopIterations)
                            throw new AvsRuntimeException("for loop exceeded iteration limit.", fors.Line);
                        SetVar(fors.VarName, new AvsValue(i));
                        try { lastValue = ExecBlock(fors.Body); }
                        catch (ContinueSignal) { continue; }
                        catch (BreakSignal) { break; }
                    }
                    break;
                }
                case AvsWhileStmt wh:
                {
                    int iters = 0;
                    while (Eval(wh.Condition).AsBool())
                    {
                        if (++iters > MaxLoopIterations)
                            throw new AvsRuntimeException("while loop exceeded iteration limit.", wh.Line);
                        try { lastValue = ExecBlock(wh.Body); }
                        catch (ContinueSignal) { continue; }
                        catch (BreakSignal) { break; }
                    }
                    break;
                }
                case AvsBreakStmt:
                    throw new BreakSignal();
                case AvsContinueStmt:
                    throw new ContinueSignal();
                case AvsTryCatchStmt tc:
                    try
                    {
                        lastValue = ExecBlock(tc.TryBody);
                    }
                    catch (Exception ex) when (ex is not ReturnSignal and not BreakSignal and not ContinueSignal)
                    {
                        SetVar(tc.CatchVar, new AvsValue(ex.Message));
                        lastValue = ExecBlock(tc.CatchBody);
                    }
                    break;
            }
        }
        return lastValue;
    }

    private AvsValue Eval(AvsExpr expr)
    {
        switch (expr)
        {
            case AvsIntExpr i: return new AvsValue(i.Value);
            case AvsFloatExpr f: return new AvsValue(f.Value);
            case AvsStringExpr s: return new AvsValue(s.Value);
            case AvsBoolExpr b: return new AvsValue(b.Value);
            case AvsArrayExpr a:
                return new AvsValue(a.Elements.Select(Eval).ToList());
            case AvsFuncLiteralExpr fl:
            {
                var caps = new Dictionary<string, AvsValue>(StringComparer.OrdinalIgnoreCase);
                foreach (var cap in fl.Captures) caps[cap] = GetVar(cap);
                return new AvsValue(new AvsUserFunc("<lambda>", fl.Params, fl.Body, caps));
            }
            case AvsIdentExpr id:
            {
                if (HasVar(id.Name)) return GetVar(id.Name);
                // Zero-argument function or filter call without parens (e.g., `intro`, `clip16`, `Width`).
                if (_functions.ContainsKey(id.Name) || IsKnownBuiltin(id.Name))
                    return Invoke(id.Name, [], new Dictionary<string, AvsValue>(StringComparer.OrdinalIgnoreCase), id.Line);
                return AvsValue.Undefined;
            }
            case AvsAssignExpr assign:
            {
                var val = Eval(assign.Value);
                SetVar(assign.Name, val, assign.IsGlobal);
                return val;
            }
            case AvsUnaryExpr u:
            {
                var v = Eval(u.Operand);
                return u.Op switch
                {
                    "-" => v.Kind == AvsValKind.Int ? new AvsValue(-v.IntVal) : new AvsValue(-v.AsDouble()),
                    "+" => v,
                    "!" => new AvsValue(!v.AsBool()),
                    _ => throw new AvsRuntimeException($"Unknown unary operator '{u.Op}'.", u.Line),
                };
            }
            case AvsBinaryExpr bin:
                return EvalBinary(bin);
            case AvsTernaryExpr t:
                return Eval(t.Condition).AsBool() ? Eval(t.WhenTrue) : Eval(t.WhenFalse);
            case AvsIndexExpr idx:
            {
                var target = Eval(idx.Target);
                foreach (var ix in idx.Indices)
                {
                    var key = Eval(ix);
                    if (target.Kind == AvsValKind.Array && target.ArrayVal != null)
                    {
                        if (key.Kind == AvsValKind.Int)
                        {
                            int k = (int)key.IntVal;
                            target = k >= 0 && k < target.ArrayVal.Count ? target.ArrayVal[k] : AvsValue.Undefined;
                        }
                        else if (key.Kind == AvsValKind.String)
                        {
                            target = LookupDictArray(target.ArrayVal, key.StrVal);
                        }
                    }
                    else
                    {
                        return AvsValue.Undefined;
                    }
                }
                return target;
            }
            case AvsCallExpr call:
            {
                var posArgs = new List<AvsValue>();
                var namedArgs = new Dictionary<string, AvsValue>(StringComparer.OrdinalIgnoreCase);
                if (call.Target != null) posArgs.Add(Eval(call.Target));
                foreach (var arg in call.Args)
                {
                    var v = Eval(arg.Value);
                    if (arg.Name != null) namedArgs[arg.Name] = v;
                    else posArgs.Add(v);
                }
                // Check if calling a function-object variable
                if (call.Target == null && HasVar(call.Name) && GetVar(call.Name) is { Kind: AvsValKind.Func, FuncVal: { } fn })
                    return InvokeUserFunc(fn, posArgs, namedArgs, call.Line);
                return Invoke(call.Name, posArgs, namedArgs, call.Line);
            }
            default:
                throw new AvsRuntimeException($"Unsupported expression {expr.GetType().Name}.", expr.Line);
        }
    }

    private static AvsValue LookupDictArray(IReadOnlyList<AvsValue> arr, string key)
    {
        foreach (var item in arr)
        {
            if (item.Kind == AvsValKind.Array && item.ArrayVal is { Count: >= 2 } pair &&
                pair[0].Kind == AvsValKind.String && pair[0].StrVal.Equals(key, StringComparison.OrdinalIgnoreCase))
                return pair[1];
        }
        return AvsValue.Undefined;
    }

    private AvsValue EvalBinary(AvsBinaryExpr bin)
    {
        if (bin.Op == "&&") return new AvsValue(Eval(bin.Left).AsBool() && Eval(bin.Right).AsBool());
        if (bin.Op == "||") return new AvsValue(Eval(bin.Left).AsBool() || Eval(bin.Right).AsBool());

        var l = Eval(bin.Left);
        var r = Eval(bin.Right);

        // Clip splicing: + (UnalignedSplice) and ++ (AlignedSplice)
        if (bin.Op is "+" or "++" && (l.IsClip || r.IsClip))
        {
            if (l.IsClip && r.IsClip)
                return new AvsValue(MakeSplice([l.ClipVal!, r.ClipVal!], aligned: bin.Op == "++", bin.Line));
            return l.IsClip ? l : r;
        }

        // String concatenation
        if (bin.Op == "+" && (l.Kind == AvsValKind.String || r.Kind == AvsValKind.String))
            return new AvsValue(l.AsString() + r.AsString());

        // Equality & comparison
        if (bin.Op is "==" or "!=")
        {
            bool eq = (l.Kind, r.Kind) switch
            {
                (AvsValKind.String, AvsValKind.String) => l.StrVal.Equals(r.StrVal, StringComparison.OrdinalIgnoreCase),
                (AvsValKind.Bool, AvsValKind.Bool) => l.BoolVal == r.BoolVal,
                (AvsValKind.Int, AvsValKind.Int) => l.IntVal == r.IntVal,
                _ when l.IsNumber && r.IsNumber => l.AsDouble() == r.AsDouble(),
                _ => l.Kind == r.Kind && ReferenceEquals(l.ClipVal, r.ClipVal),
            };
            return new AvsValue(bin.Op == "==" ? eq : !eq);
        }

        if (bin.Op is "<" or "<=" or ">" or ">=")
        {
            int cmp = l.Kind == AvsValKind.String && r.Kind == AvsValKind.String
                ? StringComparer.OrdinalIgnoreCase.Compare(l.StrVal, r.StrVal)
                : l.AsDouble().CompareTo(r.AsDouble());
            return new AvsValue(bin.Op switch
            {
                "<" => cmp < 0,
                "<=" => cmp <= 0,
                ">" => cmp > 0,
                _ => cmp >= 0,
            });
        }

        // Arithmetic (AviSynth preserves int/int integer division!)
        if (l.Kind == AvsValKind.Int && r.Kind == AvsValKind.Int)
        {
            return bin.Op switch
            {
                "+" => new AvsValue(l.IntVal + r.IntVal),
                "-" => new AvsValue(l.IntVal - r.IntVal),
                "*" => new AvsValue(l.IntVal * r.IntVal),
                "/" => new AvsValue(r.IntVal == 0 ? 0 : l.IntVal / r.IntVal),
                "%" => new AvsValue(r.IntVal == 0 ? 0 : l.IntVal % r.IntVal),
                _ => throw new AvsRuntimeException($"Unknown operator '{bin.Op}'.", bin.Line),
            };
        }

        double ld = l.AsDouble(), rd = r.AsDouble();
        return bin.Op switch
        {
            "+" => new AvsValue(ld + rd),
            "-" => new AvsValue(ld - rd),
            "*" => new AvsValue(ld * rd),
            "/" => new AvsValue(rd == 0 ? 0.0 : ld / rd),
            "%" => new AvsValue(rd == 0 ? 0.0 : ld % rd),
            _ => throw new AvsRuntimeException($"Unknown operator '{bin.Op}'.", bin.Line),
        };
    }

    // ---- Function & filter invocation ------------------------------------------------

    private AvsValue Invoke(string name, List<AvsValue> posArgs, Dictionary<string, AvsValue> namedArgs, int line)
    {
        if (_functions.TryGetValue(name, out var userFunc))
            return InvokeUserFunc(userFunc, posArgs, namedArgs, line);

        return InvokeBuiltin(name, posArgs, namedArgs, line);
    }

    private AvsValue InvokeUserFunc(
        AvsUserFunc fn,
        List<AvsValue> posArgs,
        Dictionary<string, AvsValue> namedArgs,
        int line)
    {
        if (++_callDepth > MaxCallDepth)
            throw new AvsRuntimeException($"Call depth exceeded in '{fn.Name}'.", line);

        try
        {
            // Implicit `last` injection: count leading clip parameters and check if caller omitted `last`.
            int leadingClips = 0;
            foreach (var p in fn.Params)
            {
                if (string.Equals(p.TypeName, "clip", StringComparison.OrdinalIgnoreCase)) leadingClips++;
                else break;
            }
            int passedLeadingClips = 0;
            foreach (var a in posArgs)
            {
                if (a.IsClip) passedLeadingClips++;
                else break;
            }

            var effectivePos = posArgs;
            if (leadingClips > 0 && passedLeadingClips < leadingClips &&
                !namedArgs.ContainsKey(fn.Params[0].Name) &&
                GetVar("last") is { IsClip: true } lastClip)
            {
                effectivePos = [lastClip, .. posArgs];
            }

            var scope = new Dictionary<string, AvsValue>(StringComparer.OrdinalIgnoreCase);
            if (fn.Captures != null)
                foreach (var kv in fn.Captures) scope[kv.Key] = kv.Value;

            for (int i = 0; i < fn.Params.Count; i++)
            {
                var p = fn.Params[i];
                if (namedArgs.TryGetValue(p.Name, out var nv))
                    scope[p.Name] = nv;
                else if (i < effectivePos.Count)
                    scope[p.Name] = effectivePos[i];
                else
                    scope[p.Name] = AvsValue.Undefined;
            }

            _locals.Push(scope);
            AvsValue result;
            try
            {
                result = ExecBlock(fn.Body);
            }
            catch (ReturnSignal ret)
            {
                result = ret.Value;
            }
            finally
            {
                _locals.Pop();
            }

            // Tag scene-producing zero-clip functions (like `intro`, `clip1`, `part1`, `tabsetup`)
            // with a GroupHintNode so the builder can name/group them naturally.
            if (result.IsClip && leadingClips == 0 && !fn.Name.StartsWith("<", StringComparison.Ordinal) &&
                !fn.Name.StartsWith("avssplice_", StringComparison.OrdinalIgnoreCase))
            {
                result = new AvsValue(new GroupHintNode(result.ClipVal!.Info, result.ClipVal!, fn.Name, line));
            }
            return result;
        }
        finally
        {
            _callDepth--;
        }
    }

    private bool IsKnownBuiltin(string name) => BuiltinNames.Contains(name);

    private static readonly HashSet<string> BuiltinNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Scalar/utility
        "Default", "Defined", "IsClip", "IsInt", "IsFloat", "IsString", "IsBool", "IsArray", "IsFunction",
        "Int", "Float", "Round", "Floor", "Ceil", "Abs", "Min", "Max", "Sqrt", "Pow", "Exp", "Log", "Sin", "Cos", "Pi",
        "String", "Value", "HexValue", "StrLen", "LeftStr", "RightStr", "MidStr", "FindStr", "LCase", "UCase", "ReplaceStr", "Chr",
        "Select", "Assert", "NOP", "FunctionExists", "VersionNumber", "VersionString",
        "Import", "Eval", "Apply", "Func",
        "ArraySize", "ArrayAdd", "ArrayGet", "ArraySet", "ArrayDel", "ArrayIns",
        // Clip properties
        "Width", "Height", "FrameCount", "FrameRate", "FrameRateNumerator", "FrameRateDenominator",
        "AudioRate", "AudioChannels", "HasAudio", "HasVideo", "AudioLength", "AudioLengthF", "AudioDuration",
        "IsRGB", "IsRGB32", "IsRGB24", "IsYUV", "IsYV12", "IsYV16", "IsYV24", "PixelType", "BitsPerComponent",
        // Sources
        "FFVideoSource", "FFAudioSource", "FFmpegSource2", "FFIndex",
        "LWLibavVideoSource", "LWLibavAudioSource", "LSMASHVideoSource", "LSMASHAudioSource",
        "ImageSource", "ImageReader", "WAVSource", "AviSource", "OpenDMLSource", "DirectShowSource", "DSS2",
        "BlankClip", "Blackness", "ColorBars", "ColorBarsHD",
        // Editing
        "Trim", "AudioTrim", "AlignedSplice", "UnalignedSplice", "Dissolve",
        "FadeIn", "FadeIn0", "FadeIn2", "FadeOut", "FadeOut0", "FadeOut2", "FadeIO", "FadeIO0", "FadeIO2",
        "Loop", "FreezeFrame",
        // Geometry
        "Crop", "CropBottom", "AddBorders", "Blur", "Sharpen",
        "BilinearResize", "BicubicResize", "LanczosResize", "Lanczos4Resize",
        "Spline16Resize", "Spline36Resize", "Spline64Resize", "PointResize", "GaussResize", "SincResize", "BlackmanResize",
        // FPS
        "AssumeFPS", "AssumeScaledFPS", "ChangeFPS", "ConvertFPS",
        // Audio
        "AudioDub", "AudioDubEx", "MixAudio", "Amplify", "AmplifydB", "KillAudio", "KillVideo",
        "ResampleAudio", "ConvertAudioTo16bit", "ConvertAudioToFloat", "ConvertAudioTo32bit", "ConvertAudioTo24bit", "ConvertAudioTo8bit",
        "EnsureVBRMP3Sync", "DelayAudio", "Normalize", "GetChannel", "MergeChannels", "ConvertToMono",
        // Compositing & titles
        "Overlay", "Layer", "Subtitle", "ColorKeyMask", "ShowAlpha", "ResetMask", "AddAlphaPlane", "Mask",
        "ApplyRange", "Animate",
        // Housekeeping
        "LoadPlugin", "LoadCPlugin", "Load_Stdcall_Plugin", "SetFilterMTMode", "Prefetch", "SetMemoryMax", "SetCacheMode",
        "ConvertToYV12", "ConvertToYV16", "ConvertToYV24", "ConvertToRGB32", "ConvertToRGB24", "ConvertToYUY2", "ConvertToY8", "ConvertToY",
        "ConvertBits", "AssumeFrameBased", "AssumeFieldBased", "AssumeTFF", "AssumeBFF",
    };

    private ClipNode? LeadingClip(List<AvsValue> posArgs, out List<AvsValue> rest)
    {
        if (posArgs.Count > 0 && posArgs[0].IsClip)
        {
            rest = posArgs.Count > 1 ? posArgs.GetRange(1, posArgs.Count - 1) : [];
            return posArgs[0].ClipVal;
        }
        if (GetVar("last") is { IsClip: true } lastClip)
        {
            rest = posArgs;
            return lastClip.ClipVal;
        }
        rest = posArgs;
        return null;
    }

    private (ClipNode? First, ClipNode? Second, List<AvsValue> Remaining) TwoLeadingClips(List<AvsValue> posArgs)
    {
        if (posArgs.Count >= 2 && posArgs[0].IsClip && posArgs[1].IsClip)
            return (posArgs[0].ClipVal, posArgs[1].ClipVal, posArgs.GetRange(2, posArgs.Count - 2));
        if (posArgs.Count >= 1 && posArgs[0].IsClip && GetVar("last") is { IsClip: true } lastClip)
            return (lastClip.ClipVal, posArgs[0].ClipVal, posArgs.GetRange(1, posArgs.Count - 1));
        return (null, null, posArgs);
    }

    private static AvsValue Arg(List<AvsValue> pos, Dictionary<string, AvsValue> named, int index, params string[] names)
    {
        foreach (var n in names)
            if (named.TryGetValue(n, out var nv)) return nv;
        return index >= 0 && index < pos.Count ? pos[index] : AvsValue.Undefined;
    }

    private AvsValue InvokeBuiltin(string name, List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        string low = name.ToLowerInvariant();
        switch (low)
        {
            // ---- Scalar / Language helpers -------------------------------------------
            case "default":
                return pos.Count >= 1 && pos[0].IsDefined ? pos[0] : (pos.Count >= 2 ? pos[1] : AvsValue.Undefined);
            case "defined":
                return new AvsValue(pos.Count >= 1 && pos[0].IsDefined);
            case "isclip": return new AvsValue(pos.Count >= 1 && pos[0].Kind == AvsValKind.Clip);
            case "isint": return new AvsValue(pos.Count >= 1 && pos[0].Kind == AvsValKind.Int);
            case "isfloat": return new AvsValue(pos.Count >= 1 && pos[0].IsNumber);
            case "isstring": return new AvsValue(pos.Count >= 1 && pos[0].Kind == AvsValKind.String);
            case "isbool": return new AvsValue(pos.Count >= 1 && pos[0].Kind == AvsValKind.Bool);
            case "isarray": return new AvsValue(pos.Count >= 1 && pos[0].Kind == AvsValKind.Array);
            case "isfunction": return new AvsValue(pos.Count >= 1 && pos[0].Kind == AvsValKind.Func);
            case "int": return new AvsValue((long)Math.Truncate(pos.Count >= 1 ? pos[0].AsDouble() : 0));
            case "float": return new AvsValue(pos.Count >= 1 ? pos[0].AsDouble() : 0.0);
            case "round": return new AvsValue((long)Math.Round(pos.Count >= 1 ? pos[0].AsDouble() : 0.0, MidpointRounding.AwayFromZero));
            case "floor": return new AvsValue((long)Math.Floor(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "ceil": return new AvsValue((long)Math.Ceiling(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "abs":
                return pos.Count >= 1 && pos[0].Kind == AvsValKind.Int
                    ? new AvsValue(Math.Abs(pos[0].IntVal))
                    : new AvsValue(Math.Abs(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "min":
            {
                if (pos.Count == 0) return new AvsValue(0L);
                bool allInt = pos.All(v => v.Kind == AvsValKind.Int);
                return allInt ? new AvsValue(pos.Min(v => v.IntVal)) : new AvsValue(pos.Min(v => v.AsDouble()));
            }
            case "max":
            {
                if (pos.Count == 0) return new AvsValue(0L);
                bool allInt = pos.All(v => v.Kind == AvsValKind.Int);
                return allInt ? new AvsValue(pos.Max(v => v.IntVal)) : new AvsValue(pos.Max(v => v.AsDouble()));
            }
            case "sqrt": return new AvsValue(Math.Sqrt(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "pow": return new AvsValue(Math.Pow(pos.Count >= 1 ? pos[0].AsDouble() : 0.0, pos.Count >= 2 ? pos[1].AsDouble() : 1.0));
            case "exp": return new AvsValue(Math.Exp(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "log": return new AvsValue(Math.Log(pos.Count >= 1 ? pos[0].AsDouble() : 1.0));
            case "sin": return new AvsValue(Math.Sin(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "cos": return new AvsValue(Math.Cos(pos.Count >= 1 ? pos[0].AsDouble() : 0.0));
            case "pi": return new AvsValue(Math.PI);
            case "string": return new AvsValue(pos.Count >= 1 ? pos[0].AsString() : "");
            case "value":
                return double.TryParse(pos.Count >= 1 ? pos[0].AsString() : "", NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)
                    ? new AvsValue(dv) : new AvsValue(0.0);
            case "hexvalue":
                return long.TryParse((pos.Count >= 1 ? pos[0].AsString() : "").TrimStart('$'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hv)
                    ? new AvsValue(hv) : new AvsValue(0L);
            case "strlen": return new AvsValue((long)(pos.Count >= 1 ? pos[0].AsString().Length : 0));
            case "leftstr":
            {
                string s = pos.Count >= 1 ? pos[0].AsString() : "";
                int n = Math.Clamp(pos.Count >= 2 ? pos[1].AsInt() : 0, 0, s.Length);
                return new AvsValue(s[..n]);
            }
            case "rightstr":
            {
                string s = pos.Count >= 1 ? pos[0].AsString() : "";
                int n = Math.Clamp(pos.Count >= 2 ? pos[1].AsInt() : 0, 0, s.Length);
                return new AvsValue(s[^n..]);
            }
            case "midstr":
            {
                string s = pos.Count >= 1 ? pos[0].AsString() : "";
                int start = Math.Max(1, pos.Count >= 2 ? pos[1].AsInt(1) : 1) - 1;
                if (start >= s.Length) return new AvsValue("");
                int len = pos.Count >= 3 ? Math.Clamp(pos[2].AsInt(s.Length), 0, s.Length - start) : s.Length - start;
                return new AvsValue(s.Substring(start, len));
            }
            case "findstr":
            {
                string s = pos.Count >= 1 ? pos[0].AsString() : "";
                string sub = pos.Count >= 2 ? pos[1].AsString() : "";
                int ix = s.IndexOf(sub, StringComparison.Ordinal);
                return new AvsValue((long)(ix >= 0 ? ix + 1 : 0));
            }
            case "lcase": return new AvsValue((pos.Count >= 1 ? pos[0].AsString() : "").ToLowerInvariant());
            case "ucase": return new AvsValue((pos.Count >= 1 ? pos[0].AsString() : "").ToUpperInvariant());
            case "replacestr":
            {
                string s = pos.Count >= 1 ? pos[0].AsString() : "";
                string find = pos.Count >= 2 ? pos[1].AsString() : "";
                string repl = pos.Count >= 3 ? pos[2].AsString() : "";
                return new AvsValue(find.Length == 0 ? s : s.Replace(find, repl, StringComparison.Ordinal));
            }
            case "chr": return new AvsValue(((char)(pos.Count >= 1 ? pos[0].AsInt() : 0)).ToString());
            case "select":
            {
                int ix = pos.Count >= 1 ? pos[0].AsInt() : 0;
                return ix >= 0 && ix + 1 < pos.Count ? pos[ix + 1] : AvsValue.Undefined;
            }
            case "assert":
            {
                bool ok = pos.Count >= 1 && pos[0].AsBool();
                if (!ok)
                {
                    string msg = pos.Count >= 2 ? pos[1].AsString("Assertion failed") : "Assertion failed";
                    Warn(line, $"Assert failed: {msg}");
                }
                return AvsValue.Undefined;
            }
            case "nop": return AvsValue.Undefined;
            case "functionexists":
            {
                string fn = pos.Count >= 1 ? pos[0].AsString() : "";
                return new AvsValue(_functions.ContainsKey(fn) || IsKnownBuiltin(fn));
            }
            case "versionnumber": return new AvsValue(3.7);
            case "versionstring": return new AvsValue("AviSynth+ 3.7");
            case "arraysize": return new AvsValue((long)(pos.Count >= 1 && pos[0].ArrayVal is { } arrSz ? arrSz.Count : 0));
            case "arrayadd":
            {
                var list = pos.Count >= 1 && pos[0].ArrayVal is { } a1 ? a1.ToList() : new List<AvsValue>();
                if (pos.Count >= 2) list.Add(pos[1]);
                return new AvsValue(list);
            }
            case "arrayget":
            {
                if (pos.Count >= 2 && pos[0].ArrayVal is { } a2)
                {
                    int k = pos[1].AsInt(-1);
                    if (k >= 0 && k < a2.Count) return a2[k];
                }
                return AvsValue.Undefined;
            }
            case "arrayset":
            {
                var list = pos.Count >= 1 && pos[0].ArrayVal is { } a3 ? a3.ToList() : new List<AvsValue>();
                if (pos.Count >= 3)
                {
                    int k = pos[2].AsInt(-1);
                    if (k >= 0 && k < list.Count) list[k] = pos[1];
                }
                return new AvsValue(list);
            }
            case "arrayins":
            {
                var list = pos.Count >= 1 && pos[0].ArrayVal is { } a4 ? a4.ToList() : new List<AvsValue>();
                if (pos.Count >= 3)
                {
                    int k = Math.Clamp(pos[2].AsInt(), 0, list.Count);
                    list.Insert(k, pos[1]);
                }
                return new AvsValue(list);
            }
            case "arraydel":
            {
                var list = pos.Count >= 1 && pos[0].ArrayVal is { } a5 ? a5.ToList() : new List<AvsValue>();
                if (pos.Count >= 2)
                {
                    int k = pos[1].AsInt(-1);
                    if (k >= 0 && k < list.Count) list.RemoveAt(k);
                }
                return new AvsValue(list);
            }
            case "eval":
            {
                string code = pos.Count >= 1 ? pos[0].AsString() : "";
                var stmts = AvsParser.Parse(code);
                RegisterFunctions(stmts);
                return ExecBlock(stmts);
            }
            case "import":
            {
                string rel = pos.Count >= 1 ? pos[0].AsString() : "";
                string full = ResolvePath(rel);
                if (!File.Exists(full))
                {
                    Warn(line, $"Imported script not found: {rel}");
                    return AvsValue.Undefined;
                }
                _dirStack.Push(Path.GetDirectoryName(full) ?? _dirStack.Peek());
                try
                {
                    var stmts = AvsParser.Parse(File.ReadAllText(full));
                    RegisterFunctions(stmts);
                    return ExecBlock(stmts);
                }
                finally
                {
                    _dirStack.Pop();
                }
            }
            case "apply":
            {
                if (pos.Count == 0) return AvsValue.Undefined;
                var restArgs = pos.GetRange(1, pos.Count - 1);
                if (pos[0].Kind == AvsValKind.Func && pos[0].FuncVal is { } applyFn)
                    return InvokeUserFunc(applyFn, restArgs, named, line);
                if (pos[0].Kind == AvsValKind.String)
                    return Invoke(pos[0].StrVal, restArgs, named, line);
                return AvsValue.Undefined;
            }
            case "func":
            {
                string fnName = pos.Count >= 1 ? pos[0].AsString() : "";
                return _functions.TryGetValue(fnName, out var uf) ? new AvsValue(uf) : AvsValue.Undefined;
            }

            // ---- Clip properties -----------------------------------------------------
            case "width": return new AvsValue((long)(LeadingClip(pos, out _)?.Info.Width ?? 0));
            case "height": return new AvsValue((long)(LeadingClip(pos, out _)?.Info.Height ?? 0));
            case "framecount": return new AvsValue((long)(LeadingClip(pos, out _)?.Info.FrameCount ?? 0));
            case "framerate": return new AvsValue(LeadingClip(pos, out _)?.Info.Fps.Value ?? 0.0);
            case "frameratenumerator": return new AvsValue(LeadingClip(pos, out _)?.Info.Fps.Num ?? 0L);
            case "frameratedenominator": return new AvsValue(LeadingClip(pos, out _)?.Info.Fps.Den ?? 1L);
            case "audiorate": return new AvsValue((long)(LeadingClip(pos, out _)?.Info.AudioRate ?? 0));
            case "audiochannels": return new AvsValue((long)(LeadingClip(pos, out _)?.Info.AudioChannels ?? 0));
            case "hasaudio": return new AvsValue(LeadingClip(pos, out _)?.Info.HasAudio ?? false);
            case "hasvideo": return new AvsValue(LeadingClip(pos, out _)?.Info.HasVideo ?? false);
            case "audiolength": return new AvsValue(LeadingClip(pos, out _)?.Info.AudioSamples ?? 0L);
            case "audiolengthf": return new AvsValue((double)(LeadingClip(pos, out _)?.Info.AudioSamples ?? 0L));
            case "audioduration": return new AvsValue(LeadingClip(pos, out _)?.Info.DurationSeconds ?? 0.0);
            case "isrgb": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType == PixelType.RGB32);
            case "isrgb32": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType == PixelType.RGB32);
            case "isrgb24": return new AvsValue(false);
            case "isyuv": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType != PixelType.RGB32);
            case "isyv12": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType == PixelType.YV12);
            case "isyv16": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType == PixelType.YV16);
            case "isyv24": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType == PixelType.YV24);
            case "pixeltype": return new AvsValue(LeadingClip(pos, out _)?.Info.PixelType.ToString() ?? "YV12");
            case "bitspercomponent": return new AvsValue(8L);

            // ---- Housekeeping / Plugin loading ---------------------------------------
            case "loadplugin":
            case "loadcplugin":
            case "load_stdcall_plugin":
            {
                string dll = pos.Count >= 1 ? pos[0].AsString() : "";
                string fileName = Path.GetFileName(dll);
                if (fileName.Contains("ffms2", StringComparison.OrdinalIgnoreCase))
                    DetectedLoader ??= SourceLoader.FFMS2;
                else if (fileName.Contains("lsmash", StringComparison.OrdinalIgnoreCase))
                    DetectedLoader ??= SourceLoader.LSMASHWorks;
                else if (!fileName.Contains("imageseq", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fileName))
                    Info(line, $"External plugin LoadPlugin(\"{fileName}\") ignored (native-only import).");
                return AvsValue.Undefined;
            }
            case "ffindex":
            case "setfiltermtmode":
            case "setmemorymax":
            case "setcachemode":
                return AvsValue.Undefined;
            case "prefetch":
            case "assumeframebased":
            case "assumefieldbased":
            case "assumetff":
            case "assumebff":
            case "convertbits":
            case "ensurevbrmp3sync":
            case "convertaudioto16bit":
            case "convertaudiotofloat":
            case "convertaudioto32bit":
            case "convertaudioto24bit":
            case "convertaudioto8bit":
            case "normalize":
                return LeadingClip(pos, out _) is { } passthrough ? new AvsValue(passthrough) : AvsValue.Undefined;

            // ---- Pixel format conversions --------------------------------------------
            case "converttoyv12": return ConvertPixelType(pos, PixelType.YV12);
            case "converttoyv16": return ConvertPixelType(pos, PixelType.YV16);
            case "converttoyv24": return ConvertPixelType(pos, PixelType.YV24);
            case "converttorgb32":
            case "converttorgb24": return ConvertPixelType(pos, PixelType.RGB32);
            case "converttoyuy2": return ConvertPixelType(pos, PixelType.YV16);
            case "converttoy8":
            case "converttoy": return LeadingClip(pos, out _) is { } yClip ? new AvsValue(yClip) : AvsValue.Undefined;

            // ---- Sources -------------------------------------------------------------
            case "ffvideosource":
                DetectedLoader ??= SourceLoader.FFMS2;
                return LoadVideoSource(pos, named, SourceLoader.FFMS2, includeAudio: false, line);
            case "ffaudiosource":
                DetectedLoader ??= SourceLoader.FFMS2;
                return LoadAudioSource(pos, SourceLoader.FFMS2, line);
            case "ffmpegsource2":
                DetectedLoader ??= SourceLoader.FFMS2;
                return LoadVideoSource(pos, named, SourceLoader.FFMS2, includeAudio: Arg(pos, named, 1, "atrack").AsInt(-2) != -2, line);
            case "lwlibavvideosource":
            case "lsmashvideosource":
                DetectedLoader ??= SourceLoader.LSMASHWorks;
                return LoadVideoSource(pos, named, SourceLoader.LSMASHWorks, includeAudio: false, line);
            case "lwlibavaudiosource":
            case "lsmashaudiosource":
                DetectedLoader ??= SourceLoader.LSMASHWorks;
                return LoadAudioSource(pos, SourceLoader.LSMASHWorks, line);
            case "avisource":
            case "opendmlsource":
            case "directshowsource":
            case "dss2":
                return LoadVideoSource(pos, named, null, includeAudio: Arg(pos, named, -1, "audio").AsBool(true), line);
            case "wavsource":
                return LoadAudioSource(pos, null, line);
            case "imagesource":
            case "imagereader":
                return LoadImageSource(pos, named, line);
            case "blankclip":
            case "blackness":
                return MakeBlankClip(pos, named, line);
            case "colorbars":
            case "colorbarshd":
            {
                Warn(line, $"{name}() approximated as a black BlankClip.");
                int w = Arg(pos, named, 0, "width").AsInt(low == "colorbarshd" ? 1288 : 640);
                int h = Arg(pos, named, 1, "height").AsInt(low == "colorbarshd" ? 720 : 480);
                var fps = new Rational(30000, 1001);
                var info = new AvsVideoInfo { Width = w, Height = h, Fps = fps, FrameCount = 107892, PixelType = PixelType.RGB32, HasVideo = true, HasAudio = true, AudioRate = 48000, AudioChannels = 2 };
                return new AvsValue(new BlankNode(info, 0x000000, line));
            }

            // ---- Editing & Timing ----------------------------------------------------
            case "trim": return InvokeTrim(pos, named, line);
            case "audiotrim": return InvokeAudioTrim(pos, named, line);
            case "alignedsplice":
            case "unalignedsplice":
            {
                var clips = pos.Where(a => a.IsClip).Select(a => a.ClipVal!).ToList();
                if (clips.Count == 0) return AvsValue.Undefined;
                return new AvsValue(MakeSplice(clips, aligned: low == "alignedsplice", line));
            }
            case "dissolve": return InvokeDissolve(pos, named, line);
            case "fadein": return InvokeFade(pos, named, isIn: true, isOut: false, extra: 1, line);
            case "fadein0": return InvokeFade(pos, named, isIn: true, isOut: false, extra: 0, line);
            case "fadein2": return InvokeFade(pos, named, isIn: true, isOut: false, extra: 2, line);
            case "fadeout": return InvokeFade(pos, named, isIn: false, isOut: true, extra: 1, line);
            case "fadeout0": return InvokeFade(pos, named, isIn: false, isOut: true, extra: 0, line);
            case "fadeout2": return InvokeFade(pos, named, isIn: false, isOut: true, extra: 2, line);
            case "fadeio": return InvokeFade(pos, named, isIn: true, isOut: true, extra: 1, line);
            case "fadeio0": return InvokeFade(pos, named, isIn: true, isOut: true, extra: 0, line);
            case "fadeio2": return InvokeFade(pos, named, isIn: true, isOut: true, extra: 2, line);
            case "loop": return InvokeLoop(pos, named, line);
            case "freezeframe": return InvokeFreezeFrame(pos, named, line);

            // ---- Geometry ------------------------------------------------------------
            case "crop": return InvokeCrop(pos, named, line);
            case "cropbottom":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                int b = Math.Max(0, Arg(rest, named, 0, "count").AsInt());
                var info = c.Info with { Height = Math.Max(2, c.Info.Height - b) };
                return new AvsValue(new CropNode(info, c, 0, 0, 0, b, line));
            }
            case "addborders": return InvokeAddBorders(pos, named, line);
            case "bilinearresize":
            case "bicubicresize":
            case "lanczosresize":
            case "lanczos4resize":
            case "spline16resize":
            case "spline36resize":
            case "spline64resize":
            case "pointresize":
            case "gaussresize":
            case "sincresize":
            case "blackmanresize":
                return InvokeResize(name, pos, named, line);
            case "blur":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                double amount = Arg(rest, named, 0, "amount").AsDouble(1.0);
                return new AvsValue(new BlurNode(c.Info, c, amount, line));
            }

            // ---- FPS -----------------------------------------------------------------
            case "assumefps": return InvokeFps(pos, named, FpsChangeKind.Assume, line);
            case "changefps": return InvokeFps(pos, named, FpsChangeKind.Change, line);
            case "convertfps": return InvokeFps(pos, named, FpsChangeKind.Convert, line);
            case "assumescaledfps": return InvokeAssumeScaledFps(pos, named, line);

            // ---- Audio ---------------------------------------------------------------
            case "audiodub":
            case "audiodubex": return InvokeAudioDub(pos, line);
            case "mixaudio": return InvokeMixAudio(pos, named, line);
            case "amplify":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                double factor = Arg(rest, named, 0, "amount").AsDouble(1.0);
                return new AvsValue(new AmplifyNode(c.Info, c, Math.Max(0, factor), line));
            }
            case "amplifydb":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                double db = Arg(rest, named, 0, "amount").AsDouble(0.0);
                double factor = Math.Pow(10.0, db / 20.0);
                return new AvsValue(new AmplifyNode(c.Info, c, factor, line));
            }
            case "killaudio":
            {
                var c = LeadingClip(pos, out _);
                if (c == null) return AvsValue.Undefined;
                return new AvsValue(new KillAudioNode(c.Info with { HasAudio = false, AudioRate = 0, AudioChannels = 0 }, c, line));
            }
            case "killvideo":
            {
                var c = LeadingClip(pos, out _);
                if (c == null) return AvsValue.Undefined;
                return new AvsValue(new KillVideoNode(c.Info with { HasVideo = false, Width = 0, Height = 0, FrameCount = 0, AudioDurationSeconds = c.Info.DurationSeconds }, c, line));
            }
            case "resampleaudio":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                int rate = Arg(rest, named, 0, "new_rate_numerator").AsInt(c.Info.AudioRate);
                if (rate > 0 && c.Info.HasAudio)
                    return new AvsValue(c with { Info = c.Info with { AudioRate = rate } });
                return new AvsValue(c);
            }
            case "converttomono":
            {
                var c = LeadingClip(pos, out _);
                if (c == null) return AvsValue.Undefined;
                return new AvsValue(c with { Info = c.Info with { AudioChannels = 1 } });
            }
            case "getchannel":
            case "mergechannels":
            {
                var c = LeadingClip(pos, out _);
                if (c == null) return AvsValue.Undefined;
                return new AvsValue(c);
            }
            case "delayaudio":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                double sec = Arg(rest, named, 0, "seconds").AsDouble();
                if (Math.Abs(sec) > 0.001) Warn(line, $"DelayAudio({sec:0.###}) is not directly supported; audio alignment may differ.");
                return new AvsValue(c);
            }

            // ---- Compositing & Text --------------------------------------------------
            case "overlay": return InvokeOverlay(pos, named, line);
            case "layer": return InvokeLayer(pos, named, line);
            case "subtitle": return InvokeSubtitle(pos, named, line);
            case "colorkeymask":
            {
                var c = LeadingClip(pos, out var rest);
                if (c == null) return AvsValue.Undefined;
                int color = Arg(rest, named, 0, "color").AsInt(0) & 0xFFFFFF;
                int tol = Math.Clamp(Arg(rest, named, 1, "tolerance", "tolB").AsInt(10), 0, 255);
                return new AvsValue(new ColorKeyMaskNode(c.Info, c, color, tol, line));
            }
            case "showalpha":
            {
                var c = LeadingClip(pos, out _);
                if (c == null) return AvsValue.Undefined;
                return new AvsValue(new ShowAlphaNode(c.Info, c, line));
            }
            case "resetmask":
            case "addalphaplane":
            case "mask":
            {
                var c = LeadingClip(pos, out _);
                return c != null ? new AvsValue(c) : AvsValue.Undefined;
            }
            case "applyrange": return InvokeApplyRange(pos, named, line);
            case "animate": return InvokeAnimate(pos, named, line);

            // ---- Unknown filter / external plugin ------------------------------------
            default:
            {
                var c = LeadingClip(pos, out _);
                if (_reportedUnknown.Add($"{name.ToLowerInvariant()}@{line}"))
                    Warn(line, $"Unsupported filter '{name}()' was skipped (passing through input clip).");
                if (c != null)
                    return new AvsValue(new UnknownFilterNode(c.Info, c, name, line));
                return AvsValue.Undefined;
            }
        }
    }

    // ---- Source loaders --------------------------------------------------------------

    private string ResolvePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return "";
        if (Path.IsPathRooted(rawPath)) return Path.GetFullPath(rawPath);
        return Path.GetFullPath(Path.Combine(_dirStack.Peek(), rawPath));
    }

    private MediaInfo? ProbeCached(string fullPath, int line)
    {
        if (_probeCache.TryGetValue(fullPath, out var cached)) return cached;
        var info = _probeMedia(fullPath);
        _probeCache[fullPath] = info;
        if (info == null && !File.Exists(fullPath) && _reportedMissing.Add(fullPath))
            Warn(line, $"Media file not found on disk: {Path.GetFileName(fullPath)} (using placeholder duration/dimensions).");
        return info;
    }

    private AvsValue LoadVideoSource(List<AvsValue> pos, Dictionary<string, AvsValue> named, SourceLoader? loader, bool includeAudio, int line)
    {
        string rawPath = Arg(pos, named, 0, "source", "filename").AsString();
        string fullPath = ResolvePath(rawPath);
        var probed = ProbeCached(fullPath, line);

        // Honour explicit fpsnum/fpsden when passed (e.g. AvsSplice generated scripts).
        int fpsNum = Arg(pos, named, -1, "fpsnum").AsInt(-1);
        int fpsDen = Arg(pos, named, -1, "fpsden").AsInt(1);

        Rational nativeFps = probed?.Fps is { IsValid: true } pf ? pf : Rational.Fps30;
        Rational fps = fpsNum > 0 && fpsDen > 0 ? new Rational(fpsNum, fpsDen) : nativeFps;

        int w = probed is { Width: > 0 } ? probed.Width : 1920;
        int h = probed is { Height: > 0 } ? probed.Height : 1080;
        int frames = probed is { DurationSeconds: > 0 } ? Math.Max(1, probed.FramesAt(fps)) : 10_000;
        bool hasAudio = includeAudio && (probed?.HasAudio ?? true);
        int audioRate = hasAudio ? (probed is { AudioRate: > 0 } ? probed.AudioRate : 48000) : 0;
        int audioCh = hasAudio ? (probed is { AudioChannels: > 0 } ? probed.AudioChannels : 2) : 0;

        var info = new AvsVideoInfo
        {
            Width = w,
            Height = h,
            Fps = fps,
            FrameCount = frames,
            PixelType = PixelType.YV12,
            HasVideo = true,
            HasAudio = hasAudio,
            AudioRate = audioRate,
            AudioChannels = audioCh,
            AudioDurationSeconds = probed?.DurationSeconds ?? fps.SecondsFor(frames),
            IsVfr = probed?.IsVariableFrameRate ?? false,
        };

        return new AvsValue(new SourceNode(info, fullPath, MediaKind.Video, loader, HasVideoTrack: true, HasAudioTrack: hasAudio, probed, nativeFps, line));
    }

    private AvsValue LoadAudioSource(List<AvsValue> pos, SourceLoader? loader, int line)
    {
        string rawPath = Arg(pos, named: new(), 0).AsString();
        string fullPath = ResolvePath(rawPath);
        var probed = ProbeCached(fullPath, line);

        double dur = probed is { DurationSeconds: > 0 } ? probed.DurationSeconds : 60.0;
        int rate = probed is { AudioRate: > 0 } ? probed.AudioRate : 44100;
        int ch = probed is { AudioChannels: > 0 } ? probed.AudioChannels : 2;
        var kind = probed != null ? MediaProber.GuessKind(fullPath, probed) : MediaKind.Audio;

        var info = new AvsVideoInfo
        {
            Width = 0,
            Height = 0,
            Fps = default,
            FrameCount = 0,
            HasVideo = false,
            HasAudio = true,
            AudioRate = rate,
            AudioChannels = ch,
            AudioDurationSeconds = dur,
        };

        return new AvsValue(new SourceNode(info, fullPath, kind, loader, HasVideoTrack: false, HasAudioTrack: true, probed, default, line));
    }

    private AvsValue LoadImageSource(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        string rawPath = Arg(pos, named, 0, "file", "filename").AsString();
        string fullPath = ResolvePath(rawPath);
        var probed = ProbeCached(fullPath, line);

        int start = Arg(pos, named, 1, "start").AsInt(0);
        int end = Arg(pos, named, 2, "end").AsInt(1000);
        double fpsD = Arg(pos, named, 3, "fps").AsDouble(24.0);
        Rational fps = fpsD > 0 ? Rational.FromDouble(fpsD) : new Rational(24, 1);
        int frames = Math.Max(1, end - start + 1);
        int w = probed is { Width: > 0 } ? probed.Width : 1920;
        int h = probed is { Height: > 0 } ? probed.Height : 1080;

        var info = new AvsVideoInfo
        {
            Width = w,
            Height = h,
            Fps = fps,
            FrameCount = frames,
            PixelType = PixelType.RGB32,
            HasVideo = true,
            HasAudio = false,
            AudioRate = 0,
            AudioChannels = 0,
        };

        return new AvsValue(new SourceNode(info, fullPath, MediaKind.Image, null, HasVideoTrack: true, HasAudioTrack: false, probed, fps, line));
    }

    private AvsValue MakeBlankClip(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        AvsVideoInfo baseInfo = new();
        int argOffset = 0;
        if (pos.Count > 0 && pos[0].IsClip)
        {
            baseInfo = pos[0].ClipVal!.Info;
            argOffset = 1;
        }
        else if (named.TryGetValue("clip", out var tc) && tc.IsClip)
        {
            baseInfo = tc.ClipVal!.Info;
        }

        int length = Arg(pos, named, argOffset + 0, "length").AsInt(baseInfo.FrameCount);
        int width = Arg(pos, named, argOffset + 1, "width").AsInt(baseInfo.Width);
        int height = Arg(pos, named, argOffset + 2, "height").AsInt(baseInfo.Height);
        string pixStr = Arg(pos, named, argOffset + 3, "pixel_type").AsString("");
        var pix = pixStr.ToUpperInvariant() switch
        {
            "YV12" => PixelType.YV12,
            "YV16" or "YUY2" => PixelType.YV16,
            "YV24" => PixelType.YV24,
            "RGB32" or "RGB24" => PixelType.RGB32,
            _ => baseInfo.PixelType,
        };

        var fpsVal = Arg(pos, named, argOffset + 4, "fps");
        var fpsDenVal = Arg(pos, named, argOffset + 5, "fps_denominator");
        Rational fps = baseInfo.Fps.IsValid ? baseInfo.Fps : new Rational(24, 1);
        if (fpsVal.IsDefined)
        {
            if (fpsDenVal.IsDefined && fpsDenVal.AsLong() > 0)
                fps = new Rational(fpsVal.AsLong(), fpsDenVal.AsLong());
            else if (fpsVal.Kind == AvsValKind.Int && fpsVal.IntVal > 0)
                fps = new Rational(fpsVal.IntVal, 1);
            else if (fpsVal.AsDouble() > 0)
                fps = Rational.FromDouble(fpsVal.AsDouble());
        }

        int audioRate = Arg(pos, named, argOffset + 6, "audio_rate").AsInt(baseInfo.AudioRate);
        int channels = baseInfo.AudioChannels;
        if (named.TryGetValue("channels", out var chv) && chv.IsDefined) channels = chv.AsInt(channels);
        else if (named.TryGetValue("stereo", out var stv) && stv.IsDefined) channels = stv.AsBool() ? 2 : 1;
        else if (argOffset + 7 < pos.Count && pos[argOffset + 7].IsDefined)
            channels = pos[argOffset + 7].Kind == AvsValKind.Bool ? (pos[argOffset + 7].BoolVal ? 2 : 1) : pos[argOffset + 7].AsInt(channels);

        int color = Arg(pos, named, -1, "color").AsInt(0) & 0xFFFFFF;
        bool hasAudio = audioRate > 0 && channels > 0;

        var info = new AvsVideoInfo
        {
            Width = Math.Max(2, width),
            Height = Math.Max(2, height),
            Fps = fps,
            FrameCount = Math.Max(1, length),
            PixelType = pix,
            HasVideo = true,
            HasAudio = hasAudio,
            AudioRate = hasAudio ? audioRate : 0,
            AudioChannels = hasAudio ? channels : 0,
            AudioDurationSeconds = fps.SecondsFor(Math.Max(1, length)),
        };

        return new AvsValue(new BlankNode(info, color, line));
    }

    // ---- Filter implementations ------------------------------------------------------

    private AvsValue ConvertPixelType(List<AvsValue> pos, PixelType pt)
    {
        var c = LeadingClip(pos, out _);
        if (c == null) return AvsValue.Undefined;
        return new AvsValue(c with { Info = c.Info with { PixelType = pt } });
    }

    private AvsValue InvokeTrim(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;

        int maxFrame = Math.Max(0, c.Info.FrameCount - 1);
        int first = Math.Clamp(Arg(rest, named, 0, "first_frame").AsInt(0), 0, maxFrame);
        int last;

        if (named.TryGetValue("length", out var lenVal) && lenVal.IsDefined)
        {
            int len = Math.Max(1, lenVal.AsInt());
            last = Math.Min(maxFrame, first + len - 1);
        }
        else if (named.TryGetValue("end", out var endVal) && endVal.IsDefined)
        {
            last = Math.Clamp(endVal.AsInt(), first, maxFrame);
        }
        else if (rest.Count >= 2 && rest[1].IsDefined)
        {
            int second = rest[1].AsInt();
            if (second == 0) last = maxFrame;
            else if (second < 0) last = Math.Min(maxFrame, first + (-second) - 1);
            else last = Math.Clamp(second, first, maxFrame);
        }
        else
        {
            last = maxFrame;
        }

        int count = Math.Max(1, last - first + 1);
        var info = c.Info with
        {
            FrameCount = count,
            AudioDurationSeconds = c.Info.Fps.IsValid ? c.Info.Fps.SecondsFor(count) : c.Info.AudioDurationSeconds,
        };
        return new AvsValue(new TrimNode(info, c, first, last, line));
    }

    private AvsValue InvokeAudioTrim(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;

        double start = Math.Max(0, Arg(rest, named, 0, "start").AsDouble(0));
        double totalDur = c.Info.DurationSeconds > 0 ? c.Info.DurationSeconds : 60.0;
        double end;

        if (named.TryGetValue("length", out var lenVal) && lenVal.IsDefined)
            end = start + Math.Max(0, lenVal.AsDouble());
        else if (named.TryGetValue("end", out var endVal) && endVal.IsDefined)
            end = Math.Max(start, endVal.AsDouble());
        else if (rest.Count >= 2 && rest[1].IsDefined)
        {
            double second = rest[1].AsDouble();
            if (second == 0) end = totalDur;
            else if (second < 0) end = start + (-second);
            else end = Math.Max(start, second);
        }
        else
        {
            end = totalDur;
        }

        double dur = Math.Max(0.001, end - start);
        var info = c.Info with { AudioDurationSeconds = dur };
        return new AvsValue(new AudioTrimNode(info, c, start, end, line));
    }

    private static SpliceNode MakeSplice(IReadOnlyList<ClipNode> inputs, bool aligned, int line)
    {
        // Flatten adjacent splices of matching alignment to keep chains flat.
        var flat = new List<ClipNode>();
        foreach (var inp in inputs)
        {
            if (inp is SpliceNode sp && sp.Aligned == aligned) flat.AddRange(sp.Inputs);
            else flat.Add(inp);
        }
        var first = flat[0].Info;
        int totalFrames = flat.Sum(c => c.Info.FrameCount);
        var info = first with
        {
            FrameCount = totalFrames,
            AudioDurationSeconds = first.Fps.IsValid ? first.Fps.SecondsFor(totalFrames) : flat.Sum(c => c.Info.DurationSeconds),
        };
        return new SpliceNode(info, flat, aligned, line);
    }

    private AvsValue InvokeDissolve(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var clips = new List<ClipNode>();
        int overlap = 0;
        bool overlapSet = false;
        foreach (var a in pos)
        {
            if (a.IsClip) clips.Add(a.ClipVal!);
            else if (!overlapSet && a.IsNumber) { overlap = Math.Max(0, a.AsInt()); overlapSet = true; }
        }
        if (named.TryGetValue("overlap", out var ov)) overlap = Math.Max(0, ov.AsInt());
        if (clips.Count == 0) return AvsValue.Undefined;
        if (clips.Count == 1) return new AvsValue(clips[0]);

        var first = clips[0].Info;
        int total = clips.Sum(c => c.Info.FrameCount) - (clips.Count - 1) * overlap;
        total = Math.Max(1, total);
        var info = first with
        {
            FrameCount = total,
            AudioDurationSeconds = first.Fps.IsValid ? first.Fps.SecondsFor(total) : first.AudioDurationSeconds,
        };
        return new AvsValue(new DissolveNode(info, clips, overlap, line));
    }

    private AvsValue InvokeFade(List<AvsValue> pos, Dictionary<string, AvsValue> named, bool isIn, bool isOut, int extra, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        int frames = Math.Max(0, Arg(rest, named, 0, "num_frames").AsInt(0));
        int color = Arg(rest, named, 1, "color").AsInt(0) & 0xFFFFFF;
        int added = (isIn ? extra : 0) + (isOut ? extra : 0);
        int newFrames = c.Info.HasVideo ? c.Info.FrameCount + added : c.Info.FrameCount;
        var info = c.Info with
        {
            FrameCount = newFrames,
            AudioDurationSeconds = c.Info.HasVideo && c.Info.Fps.IsValid ? c.Info.Fps.SecondsFor(newFrames) : c.Info.AudioDurationSeconds,
        };
        return new AvsValue(new FadeNode(info, c, isIn, isOut, frames, color, extra, line));
    }

    private AvsValue InvokeLoop(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        int times = Arg(rest, named, 0, "times").AsInt(-1);
        int start = Math.Clamp(Arg(rest, named, 1, "start").AsInt(0), 0, Math.Max(0, c.Info.FrameCount - 1));
        int end = Math.Clamp(Arg(rest, named, 2, "end").AsInt(Math.Max(0, c.Info.FrameCount - 1)), start, Math.Max(0, c.Info.FrameCount - 1));
        if (times < 0) times = 1000; // AviSynth infinite/huge loop fallback
        if (times == 0) times = 1;

        int rangeLen = end - start + 1;
        int newFrames = Math.Max(1, c.Info.FrameCount + rangeLen * (times - 1));
        var info = c.Info with
        {
            FrameCount = newFrames,
            AudioDurationSeconds = c.Info.Fps.IsValid ? c.Info.Fps.SecondsFor(newFrames) : c.Info.AudioDurationSeconds,
        };
        return new AvsValue(new LoopNode(info, c, times, start, end, line));
    }

    private AvsValue InvokeFreezeFrame(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        int first = Math.Clamp(Arg(rest, named, 0, "first_frame").AsInt(), 0, Math.Max(0, c.Info.FrameCount - 1));
        int last = Math.Clamp(Arg(rest, named, 1, "last_frame").AsInt(), first, Math.Max(0, c.Info.FrameCount - 1));
        int src = Math.Clamp(Arg(rest, named, 2, "source_frame").AsInt(first), 0, Math.Max(0, c.Info.FrameCount - 1));
        // Desugar into Trim + 1-frame Loop + Trim (preserving audio warning).
        var parts = new List<ClipNode>();
        if (first > 0) parts.Add(MakeTrim(c, 0, first - 1, line));
        ClipNode held = MakeTrim(c, src, src, line);
        int count = last - first + 1;
        if (count > 1)
            held = new LoopNode(held.Info with { FrameCount = count }, held, count, 0, 0, line);
        parts.Add(held);
        if (last < c.Info.FrameCount - 1) parts.Add(MakeTrim(c, last + 1, c.Info.FrameCount - 1, line));
        return new AvsValue(parts.Count == 1 ? parts[0] : MakeSplice(parts, aligned: true, line));
    }

    private static TrimNode MakeTrim(ClipNode c, int first, int last, int line)
    {
        int count = Math.Max(1, last - first + 1);
        return new TrimNode(c.Info with { FrameCount = count }, c, first, last, line);
    }

    private AvsValue InvokeCrop(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        int left = Math.Max(0, Arg(rest, named, 0, "left").AsInt());
        int top = Math.Max(0, Arg(rest, named, 1, "top").AsInt());
        int wArg = Arg(rest, named, 2, "width").AsInt(0);
        int hArg = Arg(rest, named, 3, "height").AsInt(0);

        int right = wArg > 0 ? Math.Max(0, c.Info.Width - left - wArg) : Math.Max(0, -wArg);
        int bottom = hArg > 0 ? Math.Max(0, c.Info.Height - top - hArg) : Math.Max(0, -hArg);
        int newW = Math.Max(2, c.Info.Width - left - right);
        int newH = Math.Max(2, c.Info.Height - top - bottom);

        return new AvsValue(new CropNode(c.Info with { Width = newW, Height = newH }, c, left, top, right, bottom, line));
    }

    private AvsValue InvokeAddBorders(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        int left = Math.Max(0, Arg(rest, named, 0, "left").AsInt());
        int top = Math.Max(0, Arg(rest, named, 1, "top").AsInt());
        int right = Math.Max(0, Arg(rest, named, 2, "right").AsInt());
        int bottom = Math.Max(0, Arg(rest, named, 3, "bottom").AsInt());
        int color = Arg(rest, named, 4, "color").AsInt(0) & 0xFFFFFF;
        return new AvsValue(new AddBordersNode(
            c.Info with { Width = c.Info.Width + left + right, Height = c.Info.Height + top + bottom },
            c, left, top, right, bottom, color, line));
    }

    private AvsValue InvokeResize(string resizer, List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        int w = Math.Max(2, Arg(rest, named, 0, "target_width").AsInt(c.Info.Width));
        int h = Math.Max(2, Arg(rest, named, 1, "target_height").AsInt(c.Info.Height));
        var sl = Arg(rest, named, 2, "src_left");
        var st = Arg(rest, named, 3, "src_top");
        var sw = Arg(rest, named, 4, "src_width");
        var sh = Arg(rest, named, 5, "src_height");

        return new AvsValue(new ResizeNode(
            c.Info with { Width = w, Height = h },
            c, w, h, resizer,
            sl.IsDefined ? sl.AsDouble() : null,
            st.IsDefined ? st.AsDouble() : null,
            sw.IsDefined ? sw.AsDouble() : null,
            sh.IsDefined ? sh.AsDouble() : null,
            line));
    }

    private AvsValue InvokeFps(List<AvsValue> pos, Dictionary<string, AvsValue> named, FpsChangeKind kind, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;

        Rational target = c.Info.Fps.IsValid ? c.Info.Fps : Rational.Fps30;
        if (rest.Count >= 1 && rest[0].IsClip)
        {
            target = rest[0].ClipVal!.Info.Fps;
        }
        else if (rest.Count >= 1 && rest[0].Kind == AvsValKind.String)
        {
            target = ParseFpsPreset(rest[0].StrVal) ?? target;
        }
        else if (rest.Count >= 2 && rest[0].Kind == AvsValKind.Int && rest[1].Kind == AvsValKind.Int && rest[1].IntVal > 0)
        {
            target = new Rational(rest[0].IntVal, rest[1].IntVal);
        }
        else if (rest.Count >= 1 && rest[0].IsNumber)
        {
            target = rest[0].Kind == AvsValKind.Int && rest[0].IntVal > 0
                ? new Rational(rest[0].IntVal, 1)
                : Rational.FromDouble(rest[0].AsDouble());
        }

        bool syncAudio = Arg(rest, named, -1, "sync_audio").AsBool(false);
        int newFrames = c.Info.FrameCount;
        if (kind != FpsChangeKind.Assume && c.Info.Fps.IsValid && target.IsValid && c.Info.Fps != target)
        {
            // ChangeFPS / ConvertFPS preserves duration: round half up.
            long num = (long)c.Info.FrameCount * target.Num * c.Info.Fps.Den;
            long den = target.Den * c.Info.Fps.Num;
            newFrames = Math.Max(1, (int)((num * 2 + den) / (2 * den)));
        }

        var info = c.Info with
        {
            Fps = target,
            FrameCount = newFrames,
            AudioDurationSeconds = target.IsValid ? target.SecondsFor(newFrames) : c.Info.AudioDurationSeconds,
        };
        return new AvsValue(new FpsNode(info, c, kind, target, syncAudio, line));
    }

    private AvsValue InvokeAssumeScaledFps(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;
        long mul = Math.Max(1, Arg(rest, named, 0, "multiplier").AsLong(1));
        long div = Math.Max(1, Arg(rest, named, 1, "divisor").AsLong(1));
        bool syncAudio = Arg(rest, named, 2, "sync_audio").AsBool(false);
        var cur = c.Info.Fps.IsValid ? c.Info.Fps : Rational.Fps30;
        var target = new Rational(cur.Num * mul, cur.Den * div);
        return new AvsValue(new FpsNode(c.Info with { Fps = target }, c, FpsChangeKind.Assume, target, syncAudio, line));
    }

    private static Rational? ParseFpsPreset(string s) => s.ToLowerInvariant() switch
    {
        "ntsc_film" => new Rational(24000, 1001),
        "ntsc_video" => new Rational(30000, 1001),
        "ntsc_double" => new Rational(60000, 1001),
        "pal_film" or "pal_video" => new Rational(25, 1),
        "pal_double" => new Rational(50, 1),
        "film" => new Rational(24, 1),
        _ => Rational.TryParse(s, out var r) ? r : null,
    };

    private AvsValue InvokeAudioDub(List<AvsValue> pos, int line)
    {
        var (v, a, _) = TwoLeadingClips(pos);
        if (v == null || a == null) return AvsValue.Undefined;
        // AviSynth AudioDub accepts (video, audio) OR (audio, video).
        if (!v.Info.HasVideo && a.Info.HasVideo) (v, a) = (a, v);

        var info = v.Info with
        {
            HasAudio = a.Info.HasAudio,
            AudioRate = a.Info.HasAudio ? a.Info.AudioRate : v.Info.AudioRate,
            AudioChannels = a.Info.HasAudio ? a.Info.AudioChannels : v.Info.AudioChannels,
        };
        return new AvsValue(new AudioDubNode(info, v, a, line));
    }

    private AvsValue InvokeMixAudio(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var (c1, c2, rest) = TwoLeadingClips(pos);
        if (c1 == null || c2 == null) return AvsValue.Undefined;
        var f1Val = Arg(rest, named, 0, "clip1_factor");
        var f2Val = Arg(rest, named, 1, "clip2_factor");
        double f1 = f1Val.IsDefined ? f1Val.AsDouble(0.5) : 0.5;
        double f2 = f2Val.IsDefined ? f2Val.AsDouble(0.5) : Math.Max(0, 1.0 - f1);
        return new AvsValue(new MixAudioNode(c1.Info, c1, c2, Math.Max(0, f1), Math.Max(0, f2), line));
    }

    private AvsValue InvokeOverlay(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var (baseClip, ovClip, rest) = TwoLeadingClips(pos);
        if (baseClip == null || ovClip == null) return AvsValue.Undefined;

        int x = Arg(rest, named, 0, "x").AsInt(0);
        int y = Arg(rest, named, 1, "y").AsInt(0);
        var maskVal = Arg(rest, named, 2, "mask");
        ClipNode? mask = maskVal.IsClip ? maskVal.ClipVal : null;
        double opacity = Math.Clamp(Arg(rest, named, 3, "opacity").AsDouble(1.0), 0.0, 1.0);
        string modeStr = Arg(rest, named, 4, "mode").AsString("blend");
        var mode = ParseOverlayMode(modeStr, line);

        return new AvsValue(new OverlayNode(baseClip.Info, baseClip, ovClip, mask, x, y, opacity, mode, null, line));
    }

    private OverlayMode ParseOverlayMode(string modeStr, int line) => modeStr.ToLowerInvariant() switch
    {
        "" or "blend" => OverlayMode.Blend,
        "add" => OverlayMode.Add,
        "subtract" => OverlayMode.Subtract,
        "multiply" => OverlayMode.Multiply,
        "darken" => OverlayMode.Darken,
        "lighten" => OverlayMode.Lighten,
        _ => WarnOverlayMode(modeStr, line),
    };

    private OverlayMode WarnOverlayMode(string modeStr, int line)
    {
        Warn(line, $"Overlay mode '{modeStr}' is not supported; using 'blend'.");
        return OverlayMode.Blend;
    }

    private AvsValue InvokeLayer(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var (baseClip, ovClip, rest) = TwoLeadingClips(pos);
        if (baseClip == null || ovClip == null) return AvsValue.Undefined;

        string op = Arg(rest, named, 0, "op").AsString("add").ToLowerInvariant();
        int level = Math.Clamp(Arg(rest, named, 1, "level").AsInt(257), 0, 257);
        int x = Arg(rest, named, 2, "x").AsInt(0);
        int y = Arg(rest, named, 3, "y").AsInt(0);

        double opacity = level >= 255 ? 1.0 : Math.Round(level / 255.0, 3);
        var mode = op switch
        {
            "" or "add" or "fast" => OverlayMode.Blend,
            "mul" => OverlayMode.Multiply,
            "subtract" => OverlayMode.Subtract,
            "lighten" => OverlayMode.Lighten,
            "darken" => OverlayMode.Darken,
            _ => OverlayMode.Blend,
        };
        return new AvsValue(new OverlayNode(baseClip.Info, baseClip, ovClip, null, x, y, opacity, mode, null, line));
    }

    private AvsValue InvokeSubtitle(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null) return AvsValue.Undefined;

        string text = Arg(rest, named, 0, "text").AsString("");
        var xVal = Arg(rest, named, 1, "x");
        var yVal = Arg(rest, named, 2, "y");
        int first = Math.Max(0, Arg(rest, named, 3, "first_frame").AsInt(0));
        int maxFrame = Math.Max(0, c.Info.FrameCount - 1);
        var lastVal = Arg(rest, named, 4, "last_frame");
        int last = lastVal.IsDefined
            ? Math.Max(first, Math.Min(lastVal.AsInt(maxFrame), Math.Max(first, maxFrame)))
            : Math.Max(first, maxFrame);

        string font = Arg(rest, named, 5, "font").AsString("Arial");
        double size = Math.Max(1, Arg(rest, named, 6, "size").AsDouble(18.0));
        long rawTextColor = Arg(rest, named, 7, "text_color").AsLong(0x00FFFF00);
        long rawHaloColor = Arg(rest, named, 8, "halo_color").AsLong(0x00000000);
        int align = Math.Clamp(Arg(rest, named, 9, "align").AsInt(7), 1, 9);
        var lspVal = Arg(rest, named, 11, "lsp");

        // When lsp is set, Subtitle treats literal "\n" as a line break.
        if (lspVal.IsDefined)
            text = text.Replace("\\n", "\n", StringComparison.Ordinal);

        int alphaByte = (int)((rawTextColor >> 24) & 0xFF);
        double opacity = Math.Clamp(1.0 - alphaByte / 255.0, 0.0, 1.0);
        int textRgb = (int)(rawTextColor & 0xFFFFFF);

        int haloAlpha = (int)((rawHaloColor >> 24) & 0xFF);
        int? haloRgb = haloAlpha >= 0xFF ? null : (int)(rawHaloColor & 0xFFFFFF);

        double? x = xVal.IsDefined ? xVal.AsDouble() : null;
        double? y = yVal.IsDefined ? yVal.AsDouble() : null;

        return new AvsValue(new SubtitleNode(
            c.Info, c, text, x, y, first, last, font, size, textRgb, haloRgb, opacity, align,
            Bold: true, Italic: false, Keyframes: null, line));
    }

    private AvsValue InvokeApplyRange(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null || rest.Count < 3) return AvsValue.Undefined;

        int maxFrame = Math.Max(0, c.Info.FrameCount - 1);
        int start = Math.Clamp(rest[0].AsInt(), 0, maxFrame);
        int end = Math.Clamp(rest[1].AsInt(), start, maxFrame);
        string filterName = rest[2].AsString();
        var filterArgs = new List<AvsValue> { new(MakeTrim(c, start, end, line)) };
        for (int i = 3; i < rest.Count; i++) filterArgs.Add(rest[i]);

        var mod = Invoke(filterName, filterArgs, new Dictionary<string, AvsValue>(StringComparer.OrdinalIgnoreCase), line);
        if (!mod.IsClip) return new AvsValue(c);

        var parts = new List<ClipNode>();
        if (start > 0) parts.Add(MakeTrim(c, 0, start - 1, line));
        parts.Add(mod.ClipVal!);
        if (end < maxFrame) parts.Add(MakeTrim(c, end + 1, maxFrame, line));
        return new AvsValue(parts.Count == 1 ? parts[0] : MakeSplice(parts, aligned: true, line));
    }

    private AvsValue InvokeAnimate(List<AvsValue> pos, Dictionary<string, AvsValue> named, int line)
    {
        var c = LeadingClip(pos, out var rest);
        if (c == null || rest.Count < 3) return AvsValue.Undefined;

        int startFrame = Math.Max(0, rest[0].AsInt());
        int endFrame = Math.Max(startFrame, rest[1].AsInt());
        string filterName = rest[2].AsString();
        int remaining = rest.Count - 3;

        // Support linear position animation on Overlay / Subtitle when args split evenly into start & end halves.
        if (remaining >= 2 && remaining % 2 == 0)
        {
            int half = remaining / 2;
            var startArgs = rest.GetRange(3, half);
            var endArgs = rest.GetRange(3 + half, half);

            if (filterName.Equals("Overlay", StringComparison.OrdinalIgnoreCase) &&
                startArgs.Count >= 3 && startArgs[0].IsClip && endArgs[0].IsClip)
            {
                int x0 = startArgs[1].AsInt(), y0 = startArgs[2].AsInt();
                int x1 = endArgs[1].AsInt(), y1 = endArgs[2].AsInt();
                var baseOv = InvokeOverlay([new(c), .. startArgs], new(), line);
                if (baseOv.IsClip && baseOv.ClipVal is OverlayNode ov)
                {
                    var keys = new List<OverlayKeyframe>
                    {
                        new() { Frame = startFrame, X = x0, Y = y0, Easing = KeyframeEasing.Linear },
                        new() { Frame = endFrame, X = x1, Y = y1, Easing = KeyframeEasing.Linear },
                    };
                    return new AvsValue(ov with { Keyframes = keys });
                }
            }
            else if (filterName.Equals("Subtitle", StringComparison.OrdinalIgnoreCase) &&
                     startArgs.Count >= 3)
            {
                int x0 = startArgs[1].AsInt(), y0 = startArgs[2].AsInt();
                int x1 = endArgs[1].AsInt(), y1 = endArgs[2].AsInt();
                var baseSub = InvokeSubtitle([new(c), .. startArgs], new(), line);
                if (baseSub.IsClip && baseSub.ClipVal is SubtitleNode sub)
                {
                    var keys = new List<OverlayKeyframe>
                    {
                        new() { Frame = startFrame, X = x0, Y = y0, Easing = KeyframeEasing.Linear },
                        new() { Frame = endFrame, X = x1, Y = y1, Easing = KeyframeEasing.Linear },
                    };
                    return new AvsValue(sub with { Keyframes = keys });
                }
            }
        }

        Warn(line, $"Animate(\"{filterName}\") cannot be represented natively and was skipped.");
        return new AvsValue(new UnknownFilterNode(c.Info, c, $"Animate:{filterName}", line));
    }
}
